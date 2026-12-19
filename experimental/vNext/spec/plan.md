# Plan

The plan is the composer's product (choice 5): everything a node needs to run a world, or to be a node, fixed once at
publish time. Nodes only map plans and switch between them at tick boundaries. This file defines `build_key` and the
interface hash, the plan's bytes (instances, bindings, schedule, seats, ports, exports, present fields, budget,
frame-program reference, migration programs), and what compose refuses. The reader, writer, the migration deriver and
the reference migration interpreter are `bootstrap/Formats/Plan.cs` and `Migration.cs`.

## 1. Products and their keys

```
source_hash = SHA-256(tag("puck.source.v1") ‖ str module name ‖ u64 length ‖ bytes)
                 the module's own text in UTF-8
compiler_id = SHA-256(tag("puck.compiler.v1") ‖ u32 n ‖ (str library ‖ u64 length ‖ code)*n)
                 the bootstrap compiler and every Puck library it reaches, sorted by name; code is below
build_key   = SHA-256(tag("puck.build.v1") ‖ source_hash ‖ compiler_id ‖ str target ‖ str options ‖
                      u32 n ‖ (str import name ‖ interface hash)*n)
                 the imports in source order, as the module names them, each with the interface hash its lock resolves
target      = "x86-64-v3+spirv-1.6"      the products one build makes: the PKM image and the module's SPIR-V shaders
options     = "" in v1; later "key=value" pairs sorted by key, joined by ';'
```

Imports are **ordered and named** in `build_key`, so swapping which interface two import names resolve to changes the
key (the attack on C 4 found the sorted multiset of hashes did not). A `build_key` names one build's outputs: the image,
the interface and the shaders. The channel's `GET /d/<build_key>` (`spec/channel.md`) returns a signed association, so
a machine that finds the key there fetches the outputs and never rebuilds.

A `.puck` file may hold several modules and worlds, so a module's source is its own text: the bytes run from the word
`module` to the end of its last item. Two modules of one file have two keys, and an edit to a world rebuilds no module. No
product depends on where a file lies, so no key does: moving a file, or giving the compiler other paths beside it, changes
nothing (law `products/key-ignores-path`).

**Which compiler.** A library's code is every byte of its deterministic Release build, with zeros in the fields that say how it
was built and not what it does: the debug directory and its data, the PE header's time stamp and the module id, which all follow
the PDB. So the `compiler_id` is the same on every OS and in every checkout, and moves with any instruction, constant or table,
not with a comment or a line ending (law `compiler/identity-is-code`). An identity that moves too often costs a build; one that
failed to move would let a machine take another compiler's products for its own, so it also moves with changes that leave every
product alone: a refactoring, or code no product depends on. One SDK compiles it everywhere (law `compiler/one-sdk`). What
it does not see is the .NET runtime the compiler runs on: a runtime that computed differently would give other products under the
same key. A compiler with a library missing has no identity and refuses (law `compiler/whole`).

A module that migrates (`lang.md` §2) reads its predecessor's state, so its image depends on that layout: its
`build_key` has one more import, last, named `old`, whose hash is the predecessor's layout hash. `old` is a word of the
language, so no module has the name. A module implementing a declared interface adds `implements <Interface>` to its
`build_key`.

**A product's name is its content's alone.** The `compiler_id` is in the `build_key`, which decides what a machine may
fetch instead of building, and in no product: an image, interface, shader, layout, frame program or plan names neither its
source nor its compiler. So a colour edit leaves the image, its `sim_plan` (§2) and every state hash as they were, and so does
an edit to the compiler that changes none of its output (laws `products/names-are-content`, `products/node-names-are-content`).
The same sources give the same names on every OS: law `products/names` holds each machine to one table.

**The interface** is the compiler's product (types, signatures, effects, costs, layouts of exported types, the values of
exported constants, the order of export ordinals). Its bytes are the compiler's to define (P1); every other piece treats it as
a digest. The **interface hash** is the SHA-256 of those bytes. It holds every type its exports rest on, each with the
module that declares it: a function that takes `&Vk.Submit` has that struct in its own module's interface, members and
all. So an importer depends on one hash for each module it imports, whichever module a type comes from. Changing an
exported struct, enum or constant rebuilds the importers of each module whose interface holds it, and an edit of what is
not exported, or of the order types and constants stand in, rebuilds none. What others rely on: an image's export
ordinals and signature hashes are the interface's (`spec/image.md` §2); a module whose interface hash is unchanged by an
edit needs no importer rebuilt. A **declared interface** (`lang.md` §9) is made from its declaration alone: its own name,
its functions' signatures, types and effects, and its declared cost ceilings, never an implementer's name or measured costs. Each
module that implements it is checked against it (the same functions in order, equal signatures, an effect it allows,
proved costs within the ceilings), records that it implements it, and has it as its interface; so an importer's image
names one hash and binds, by the seal phase's interface check (`PKM22`), to whichever implementation a plan names. The
composer binds an import of a declared interface to the one implementation the world or node instances (a node instances
its platform's os module), never to another implementer compiled beside it; none or two is `W012`. A
`platform` interface is implemented once per platform by its `os` module, and each platform's node plan names its own.

## 2. The plan's bytes

```
off  size  field
0    8     magic 50 55 43 4B 50 4C 4E 01 ("PUCKPLN", version 1)
8    4     kind: 1 world plan, 2 node plan
12   4     platform: 0 for a world plan (shared by every platform); 1 Windows or 2 Linux for a node plan (node.win,
           node.linux; node.efi and the consoles' are doors, unassigned in v1)
16   4     sim section size S
20   4     present section size P
24   4     budget section size B
28   4     zero
32   S     sim section
32+S P     present section
32+S+P B   budget section; the plan ends here
```

Three hashes come from one plan:

| Hash | Over | Used by |
|---|---|---|
| plan hash | every byte (the product name) | `TickInput`'s switch and the chain (`spec/input.md`), the manifest |
| `sim_plan` | `SHA-256(tag("puck.simplan.v1") ‖ u32 kind ‖ u32 os ‖ sim section)` | the state hash (`spec/layout.md` §9) |
| present schema | `SHA-256(tag("puck.present.v1") ‖ present section)` | present slots (`spec/layout.md` §10), the frame program |

The `os` field of the header is the platform; `PlanOs` in the code.

`puckc compose` writes a world plan from each `world` and a node plan from each `node` (`lang.md` §7). In a node plan the
blocks are the node's instances, its arena holds their state and migrates as a world's does (§6), and its `seats`, `ports`,
`exports` and present section are empty. The first instance lies at offset 64 or later in every plan, even where the
world block is empty.

So an edit that changes only presentation (a colour, a shader) changes the plan hash, and with it the chain, but not
`sim_plan`: state hashes run on unchanged across it.

### The sim section, in order

```
str     family              the world family ('slice'), or 'node'
u32     rate                ticks per second; divides 50,400 (PLN04)
u32     arena size          a multiple of 4096 (spec/layout.md §6)
u32     entry block         node plans: the block whose image exports 'run' and the workers; world plans: 0xFFFFFFFF
u32     run ordinal         node plans: the ordinal of 'run' in that image; world plans: 0xFFFFFFFF
u32 n   code table          n mapped bindings (spec/image.md §4):
          u32 k, {u32 isa, D image}[k]   one image per instruction set, sorted by ISA (v1: ISA 1 only), all
                                         implementing the same interface, so one world plan serves every ISA
          u32 m   slots, one per import of the image, in import order:
                    u32 target   a code-table index, 0xFFFFFFFF for a data cell, or 0xFFFFFFFE for a platform import
                    u32 ordinal  the target's export ordinal (0 for a data cell)
u32 n   blocks              block 0 is the world block, key '_world'; then one per instance, in arena order:
          str     key        the instance's key (spec/layout.md §5), '_world' for block 0
          u16 w, str was[w]  the instance's earlier keys
          D       layout     its descriptor's hash
          u32     offset     in the arena, a multiple of 64
          u32     size       the descriptor's size
          u32     code       its code-table index (0xFFFFFFFF for the world block)
          u32     tick       its tick export ordinal, or 0xFFFFFFFF
          u32     migrate    its migrate export ordinal, or 0xFFFFFFFF
          u32 r, u32 read[r]    arena offsets of what it reads, in its interface's input order (TickEnv.read)
          u32 w, u32 write[w]   arena offsets of the outbound event ports it writes (TickEnv.write)
u32 n   schedule            block indices, each instance block once, in tick order (§4)
u32 n   prev copies         {u32 from, u32 to, u32 length}: arena copies made at the start of every tick (§4)
u32 n   seats               {str key, D command layout, u32 offset in the world block}
u32 n   ports               {str key, u32 kind (1 sampled in, 2 event in, 3 event out), D record layout,
                             u32 offset of its state (spec/input.md §5), u32 capacity, u32 max bytes,
                             str source ('family.export' for an inbound port, '' for outbound)};
                             a sampled port has capacity 1 and max bytes its record's size (PLN16)
u32 n   exports             {str key, u32 kind (1 sampled, 2 event), D record layout, u32 offset, u32 size}
u32 n   migrations          {D from: a predecessor's arena digest (§3), program: u32 n, ops[n] (§6)}
```

Lists are sorted: seats, ports and exports by key (bytewise), migrations by `from`; blocks and the code table are in
the composer's order, which is part of the plan. All block keys and their `was` entries are pairwise distinct
(`PLN09`). Read offsets must fall inside a block (`PLN08`). An instance read outside the world block must
point into an earlier scheduled instance (`PLN07`).

### The present section

```
u32     present size        P, the present block's size (spec/layout.md §10)
u32 n   present fields      {u32 from (arena offset), u32 to (present block offset), u32 length}, sorted by 'to'
u32 n   frame programs      {u32 GPU code target, D frame program}: one per target, sorted (v1: target 1, SPIR-V);
                            none for a world without a frame. One world plan serves every GPU executor
```

### The budget section

The world's declared budget and the composer's proved need, as `spec/budget.md` §2 defines them.

## 3. Arena, blocks and what an instance sees

The arena digest names a layout of the whole arena, and keys migrations:

```
arena digest = SHA-256(tag("puck.arena.v1") ‖ u32 arena size ‖ u32 n ‖ (str key ‖ D layout ‖ u32 offset ‖ u32 size)*n)
```

over the blocks in plan order. Two plans with equal arena digests carry state by identity: a code-only or
presentation-only edit needs no migration at all.

Blocks do not overlap, lie inside the arena, and each starts at a multiple of 64 (PLN05). Every port's complete state
including its entries and padding (input.md §5) fits the world block. Every export fits the arena (`PLN08`).
At compose and admission, resolve the descriptors (`Plan.CheckLayouts`). Each sampled export size and sampled
port maximum equals its record descriptor's size. Each seat fits both the world block and a u16 command length.
In `plan/ports` the `pos` record is `layout/position` (16 bytes), a prefix of the 32-byte instance.
An instance's `read` offsets
point at the seats, ports and exported fields it is bound to, in its interface's input order; its `write` offsets at
the outbound event ports it emits into. A sampled read points to the record (`port.offset + 40`), so the same tick
can consume either a seat or a sampled record. Event reads and writes point to the start of the port state.
The scheduler builds each instance's `TickEnv` (`spec/abi.md` §1) from these
once per plan.

## 4. One tick, in order

For world `W` at tick `t` (the node's scheduler, P1):

1. If `TickInput_t` carries a switch to plan `B`: run the migration (§6) from the running plan's arena into a fresh
   arena for `B`, and `B` is now the plan. On a refusal, tick `t` runs under the old plan with neutral input: the
   tick's records were sealed against `B`'s seat and port tables, so all of them are dropped, and the refusal is
   reported (`spec/input.md` §6).
2. Make the plan's `prev` copies (they hold tick `t - 1`'s values for every `prev` read), into the world block's
   `prev_<i>` fields (`spec/layout.md` §6).
3. Apply `TickInput_t` to the world block, in `spec/input.md` §5's order (routes, commands, samples, events,
   acknowledgements).
4. Call each scheduled instance's `tick(self, env)` in schedule order.
5. Hash the arena (`spec/layout.md` §9) and extend the chain (`spec/input.md` §3).
6. Publish the present block (`spec/layout.md` §10) and the sampled exports' records.

The schedule is the topological order of "reads an export of", ties broken by instance key (bytewise); a same-tick
cycle is refused (`PLN07`) and the language's error names the `prev` that breaks it.

## 5. Present fields

Each present field copies `length` bytes from the arena after the tick into the present block. The fields are exactly
those some presentation code reads through `shown(...)`, so the frame reads nothing else of the world.

## 6. Migration programs

Check all writes against the candidate arena when reading the plan. Once the predecessor is known, check all
reads against its arena, including the complete occupancy words of `shrink` and the old block of `call`. A range
error refuses the program (`PLN11`) before any op runs.

A migration takes the old arena (read-only) and a new arena that starts as the new plan's default images (every
block's descriptor's defaults, gaps zero), and runs its ops in order. A program is `u32 n`, then `n` ops; each op is `u8 op`, three zero bytes, then:

| Op | Payload | Effect |
|---|---|---|
| 1 `copy` | `u32 from, u32 to, u32 length` | copies old bytes into the new arena |
| 2 `sext` | `u32 from, u32 to, u32 count, u8 from size, u8 to size, u16 0` | sign-extends `count` little-endian integers, from 1, 2, 4 or 8 bytes to a larger 2, 4, 8 or 16 |
| 3 `zext` | the same | zero-extends them |
| 4 `shrink` | `u32 pool (old offset), u32 old capacity, u32 new capacity` | refuses (at the switch tick, deterministically) if any slot `≥ new capacity` is live in the old pool |
| 5 `nullh` | `u32 first (new offset), u32 count, u32 stride, u32 limit` | zeroes each handle at `first + k × stride` whose index is `≥ limit` |
| 6 `seed` | `u32 to, str instance key, str field path` | seeds a new stream (`spec/arithmetic.md` §4) |
| 7 `call` | `u32 block (new), u32 old offset, u32 old size` | calls the block's `migrate` export with the old block, the new block and a `MigrateEnv`; a refusal (return 1) refuses the switch with its reason |

A program's derivation from two descriptors follows `spec/layout.md` §7, block by block (matched by key or `was`).
Removed blocks are dropped; added blocks keep their defaults. A field the deriver cannot carry is refused at compose
with `LAY08`'s text, unless the instance's authored `migrate` covers it, in which case the program ends with that
block's `call`. Each `from` digest is a predecessor the composer was given (the channel's accepted plans for the world,
`spec/input.md` §6); a switch from a predecessor with no program and a different arena digest is refused at prepare
(`PLN10`). The node plan's own arena migrates by the same ops when the core updates itself (`spec/abi.md` §6).

On a platform without the 'maps code' capability (`spec/image.md` §8), a switch is possible only to a plan whose code
entries are all linked into the executable; such a switch, its derived migration and its frame programs need no new
code, so a layout, constant-block, shader or frame edit stays hot there and a tick edit does not.

## 7. What compose refuses

The composer refuses, before anything is published, with the language's diagnostics (`lang.md` has those of the slice; the rest are constructs after the slice, not yet there), the layout refusals
(`spec/layout.md`) and the budget refusals (`spec/budget.md`), and these:

| Code | Text |
|---|---|
| `PLN01` | `plan ends inside {field}; the bytes are truncated: fetch the plan again by hash` |
| `PLN02` | `magic is not PUCKPLN version 1; this is not a plan, or it is from a newer composer` |
| `PLN03` | `{field} is {value}; a world plan has kind 1 and os 0, a node plan kind 2 and os 1 or 2`. For entry fields, `entry block {block} and run ordinal {ordinal} must name a node instance and its run export, or both be 0xffffffff for a world; recompose the plan` |
| `PLN04` | `rate {rate} does not divide 50400; choose a rate such as 30, 60 or 120` |
| `PLN05` | `block '{key}' at {offset} (size {size}) overlaps another, leaves the arena of {arena} bytes, or is not 64-aligned; recompose the plan` or `block 0 must be '_world' at arena offset 0 with no code or exports; recompose the plan` |
| `PLN06` | `code entry {entry} slot {slot} names entry {target}, which does not exist, or the imports form a cycle; recompose the plan` |
| `PLN07` | `the schedule is not each instance once in an order where every read follows its writer: {detail}; recompose, and break a same-tick cycle with prev` |
| `PLN08` | `{what} offset {offset} (length {length}) is outside the arena or the world block; recompose the plan` |
| `PLN09` | `{list} is not sorted or has a duplicate key '{key}'; recompose the plan` |
| `PLN10` | `no migration from arena {from}; the predecessor was not given to compose, so recompose against the running plan` |
| `PLN11` | `migration op {i} is {op}, which is not an op or has bytes outside an arena; recompose the plan` |
| `PLN12` | `import '{name}' of '{module}' is bound to nothing; bind it in the world, or remove the import` |
| `PLN13` | `'{module}' imports {name}@{want} but the plan binds it to {got}; rebuild '{module}' against {got}, or bind the plan to {want}` |
| `PLN14` | `the export key '{key}' is declared twice; rename one` |
| `PLN15` | `port '{port}' expects {want} but '{source}' exports {got}; make both sides use the same record type` |
| `PLN16` | `sampled port '{port}' has capacity {c}; a sampled port holds one record: capacity 1 and max bytes its record's size` |
| `PLN99` | `plan is not in canonical form at byte {offset}; recompose it` |

At the switch tick, a migration's data-dependent refusal uses `PLN20`: `the switch to {plan} was refused at tick {tick}:
{reason}; the running plan continues`.

## Vectors

[`plan/`](vectors/README.md#plan): world plans of the slice and its edits, node plans, and the refusals (`PLN10` and `PLN20` are checked in `PlanLaws`; `PLN12`–`PLN15` are not yet emitted); each accepted one gives its plan hash, `sim_plan`, present schema and arena
digest. [`source/`](vectors/README.md#source) gives `source_hash` and `build_key` for small modules, including the swapped-imports case.
[`products/`](vectors/README.md#products) pins the names of every product of the compiler's fixtures.
