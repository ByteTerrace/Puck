# Plan

The plan is the composer's immutable runtime description of a world or a node (`bootstrap/Formats/Plan.cs`,
`Migration.cs`). Nodes map plans and switch between them at tick boundaries.

## 1. Products and their keys

```
source_hash = SHA-256(tag("puck.source.v1") ‖ str module name ‖ u64 length ‖ UTF-8 bytes)
compiler_id = SHA-256(tag("puck.compiler.v1") ‖ u32 n ‖ (str library ‖ u64 length ‖ code)*n)
build_key   = SHA-256(tag("puck.build.v1") ‖ source_hash ‖ compiler_id ‖ str target ‖ str options ‖
                      u32 n ‖ (str import name ‖ interface hash)*n)
target      = "x86-64-v3+spirv-1.6"
options     = ""   (v1)
```

- **Module text** runs from `module` through the end of the module's last item, independent of file path or sibling
  modules and worlds in the same `.puck` file.
- **`compiler_id`** hashes the sorted deterministic Release assemblies of `puckc` and its libraries with PE timestamps,
  module IDs and debug directories zeroed; a compiler missing any library refuses to produce an identity.
- **Imports** appear in source order with their resolved interface hashes. A module with a `migrate` block appends a
  final import named `old` holding its predecessor's state layout hash, and a module implementing a declared interface
  records `implements <Interface>` in its key.
- **Build associations** (`GET /d/<build_key>`, `spec/channel.md` §5) record `image`, `interface` and `shader` digests.
  Open: `puckc` does not fetch `/d/<build_key>` yet, and composing without compiling also needs state-layout and pass
  metadata.
- **Content names:** no product embeds `source_hash` or `compiler_id`.
- **Interfaces** (named by SHA-256) record exported types (with defining module), constants, ordered export ordinals,
  signatures, effects and power-of-two cost classes. A **declared interface** hashes its declaration alone (name, ordered
  signatures, effects and cost ceilings); every conforming implementation publishes that declared interface hash, and
  `puckc compose` binds an interface import to the unique implementation instanced in the world or node (`W012`, `PKM22`).

## 2. The plan's bytes

```
off    size  field
0      8     magic 50 55 43 4B 50 4C 4E 01 ("PUCKPLN", version 1; PLN02)
8      4     kind: 1 world plan, 2 node plan (PLN03)
12     4     os (platform): 0 for a world plan; 1 Windows or 2 Linux for a node plan (PLN03)
16     4     sim section size S
20     4     present section size P
24     4     budget section size B
28     4     zero
32     S     sim section
32+S   P     present section
32+S+P B     budget section; the plan ends here
```

| Hash | Over | Used by |
|---|---|---|
| plan hash | every byte of the plan | `TickInput` switch, chain (`spec/input.md`), manifest |
| `sim_plan` | `SHA-256(tag("puck.simplan.v1") ‖ u32 kind ‖ u32 os ‖ sim section)` | state hash (`spec/layout.md` §9), unchanged by presentation edits |
| present schema | `SHA-256(tag("puck.present.v1") ‖ present section)` | present slots (`spec/layout.md` §10), frame program |

Node plans have empty `seats`, `ports`, `exports` and present sections. In every plan, the first instance lies at offset
64 or later, even when `_world` is empty.

### The sim section, in order

```
str     family              world family ('slice'), or 'node'
u32     rate                ticks per second, dividing 50,400 (PLN04)
u32     arena size          a multiple of 4096 (spec/layout.md §6)
u32     entry block         node plans: instance exporting 'run' and workers; world plans: 0xFFFFFFFF (PLN03)
u32     run ordinal         node plans: ordinal of 'run' in that image; world plans: 0xFFFFFFFF (PLN03)
u32 n   code table          n mapped bindings (spec/image.md §4; acyclic, PLN06):
          u32 k, {u32 isa, D image}[k]          sorted by ISA (v1: ISA 1), all sharing one interface
          u32 m, {u32 target, u32 ordinal}[m]   per import: code index, 0xFFFFFFFF/0 cell, or 0xFFFFFFFE/0 platform
u32 n   blocks              block 0 '_world' at offset 0 (no code or exports), then instances at 64-aligned offsets:
          str key, u16 w, str was[w], D layout, u32 offset, u32 size, u32 code, u32 tick, u32 migrate,
          u32 r, u32 read[r] (TickEnv.read offsets), u32 w, u32 write[w] (TickEnv.write offsets)
u32 n   schedule            each instance block index once, in tick order (§4, PLN07)
u32 n   prev copies         {u32 from, u32 to, u32 length}: arena copies into '_world' before each tick
u32 n   seats               {str key, D command layout, u32 offset in '_world'}, sorted by key
u32 n   ports               {str key, u32 kind (1 sampled in, 2 event in, 3 event out), D record layout,
                             u32 offset, u32 capacity, u32 max bytes, str source}, sorted by key (PLN16)
u32 n   exports             {str key, u32 kind (1 sampled, 2 event), D record layout, u32 offset, u32 size}, sorted
u32 n   migrations          {D from (predecessor arena digest), u32 n, ops[n] (§6)}, sorted by 'from'
```

All sorted lists are strictly ordered without duplicates (`PLN09`), all block keys and `was` names are pairwise distinct
(`PLN09`), and all offsets and sizes lie within their arena or `_world` bounds (`PLN05`, `PLN08`).

### The present and budget sections

```
u32     present size        P, the present block's size (spec/layout.md §10)
u32 n   present fields      {u32 from, u32 to, u32 length}, strictly sorted by 'to'
u32 n   frame programs      {u32 target, D program}, sorted by target (v1: target 1, SPIR-V; empty when headless)
```

The budget section follows `spec/budget.md` §2.

## 3. Arena, blocks and what an instance sees

```
arena digest = SHA-256(tag("puck.arena.v1") ‖ u32 arena size ‖ u32 n ‖ (str key ‖ D layout ‖ u32 offset ‖ u32 size)*n)
```

Plans with equal arena digests carry state without migration. `Plan.CheckLayouts` checks that each seat fits `_world` and
a `u16` command length, and that sampled port `max bytes` and sampled export `size` match their record descriptor's size
(`PLN08`, `PLN16`). Instance `read` offsets point to bound seats, exported fields, event port headers, or sampled port
`record` fields (`port_<key>/record` in `_world`: `port.offset + round(40, align)`, which is 40 unless the record is
16-aligned); `write` offsets point to outbound event port headers.

## 4. One tick, in order

At tick `t`:
1. If `TickInput_t` proposes a switch to plan `B`, run §6's migration into a fresh arena for `B` and adopt `B`; on a
   refusal (`PLN20`), keep the running plan, drop `TickInput_t`'s `B`-indexed records for neutral input, and report
   (`spec/input.md` §6).
2. Copy `prev copies` into `_world`'s `prev_<i>` fields.
3. Apply `TickInput_t` to `_world` (`spec/input.md` §5).
4. Call each scheduled instance's `tick(self, env)` in topological read order (ties broken bytewise by key; same-tick
   cycles refused `PLN07`).
5. Hash the arena (`spec/layout.md` §9) and extend the chain (`spec/input.md` §3).
6. Publish the present block (`spec/layout.md` §10) and sampled exports.

## 5. Present fields

Each present field copies `length` bytes read through `shown(...)` from the arena into the present block after the tick.

## 6. Migration programs

All writes against the candidate arena and all reads against the predecessor arena (including full `shrink` occupancy
words and `call` old blocks) are validated before any op executes (`PLN11`). Starting from the candidate plan's default
images, `u32 n` ops (`u8 op`, three zero bytes, payload) execute in order:

| Op | Payload | Effect |
|---|---|---|
| 1 `copy` | `u32 from, u32 to, u32 length` | copies old bytes into the new arena |
| 2 `sext` / 3 `zext` | `u32 from, u32 to, u32 count, u8 from_size, u8 to_size, u16 0` | sign- or zero-extends `count` integers from `1, 2, 4, 8` bytes to a wider `2, 4, 8, 16` |
| 4 `shrink` | `u32 old_pool, u32 old_capacity, u32 new_capacity` | refuses at the switch tick if any slot `≥ new_capacity` is live |
| 5 `nullh` | `u32 first, u32 count, u32 stride, u32 limit` | zeroes handles at `first + k × stride` whose index is `≥ limit` |
| 6 `seed` | `u32 to, str instance_key, str field_path` | seeds a newly added stream (`spec/arithmetic.md` §4) |
| 7 `call` | `u32 new_block, u32 old_offset, u32 old_size` | calls `migrate(old, new, env)`; return 1 refuses the switch (`PLN20`) |

Derived steps follow `spec/layout.md` §7; switching from a predecessor with a different arena digest and no migration
entry is refused at prepare (`PLN10`). Open: node-plan arena migration (`stub.puck` reuses the first node plan's arena
in place today, `spec/abi.md` §6) and ahead-of-time-linked plan switches on platforms without `maps code`.

## 7. What compose refuses

| Code | Text |
|---|---|
| `PLN02` | `magic is not PUCKPLN version 1; this is not a plan, or it is from a newer composer` |
| `PLN04` | `rate {rate} does not divide 50400; choose a rate such as 30, 60 or 120` |
| `PLN10` | `no migration from arena {from}; the predecessor was not given to compose, so recompose against the running plan` |

Other plan refusal codes (`Plan.cs`, `Migration.cs`, `Compose.cs`): `PLN01`, `PLN03`, `PLN05`, `PLN06`, `PLN07`,
`PLN08`, `PLN09`, `PLN11`, `PLN12`, `PLN13`, `PLN14`, `PLN15`, `PLN16`, `PLN20`, `PLN99`.

## Vectors

[`plan/`](vectors/README.md#plan), [`source/`](vectors/README.md#source) and [`products/`](vectors/README.md#products).
