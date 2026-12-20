# Plan

The plan is the composer's immutable runtime description of a world or a node (`bootstrap/Formats/Plan.cs`,
`Migration.cs`). Nodes map plans and switch between them at tick boundaries.

## 1. Products and their keys

```
source_hash = SHA-256(tag("puck.source.v1") ‖ str module name ‖ u64 length ‖ UTF-8 text)
compiler_id = SHA-256(tag("puck.compiler.v1") ‖ u32 n ‖ (str library ‖ u64 length ‖ code)*n)
build_key   = SHA-256(tag("puck.build.v1") ‖ source_hash ‖ compiler_id ‖ str target ‖ str options ‖
                      u32 n ‖ (str name ‖ hash)*n)                what it is made from
target      = "x86-64-v3+spirv-1.6"
options     = ""   (v1)
```

- **Module text** is the module's tokens from `module` through its last item, with an LF between two where a line begins and one space elsewhere, and
  an LF after the last. Within tokens write CRLF as LF. Skip examples, keeping a break on either side between the surrounding tokens.
  Comments, examples, empty lines, the file's path and its other modules are absent, so they rebuild nothing.
- **Compiler identity** includes `puckc` and every transitively referenced `Puck.*` assembly, sorted by ordinal name
  without `.dll`. Take all file bytes, zeroing the COFF timestamp, the 16-byte module ID, the debug directory and
  each range it points to. PDB changes then leave the key alone. A missing assembly prevents identification.
- **What it is made from** stands in this order:
  1. `implements <Interface>`, or `implements platform <Interface>` for an OS implementation, with the declared interface's hash.
  2. `old` with the predecessor's layout hash when compiling against old state.
  3. Each question that its check asked of another module, with the hash of the answer. `Module.name` asks how one name is declared: the answer is
     the interface of that module with this one name in it, a function with its float form. `Module.` asks for the module alone, `Module.*`
     for all of its interface, and `Module.?` whether the sources have it. What its examples asked is not here, so an example changes no key.
     `Module.name()` asks for what a call of a function rests on, as a constant does that was worked out by it: the function's hash. Where the body does
     not travel it is the hash of `<binding hash> <function's hash>`, and for a declared interface the binding hash alone.
  4. `Module.name()` in the same way for each function of another module that its code calls.

  An instance that is given other [numbers](lang.md#8-worlds) than its module names has an image and shaders of its own, with the
  numbers in them like constants. Their key is over the module's key, and the numbers under `given`. The check and the interface are
  the module's. Instances with the same numbers have the same image.

  The checker knows other modules only by [asking](../bootstrap/Compiler/Front/Doors.cs), and what it asked is written down. A session finds a module by
  its text and asks the same again. While the answers of 3 are the same the check stands, and while those of 4 are the products do. So a new
  export that nobody asked for builds nobody again.
- **A function's hash** is over its module's name and its PIR ([text form](pir.md)), followed by each function and table that it uses, by name and hash, in the
  order of their first use. No function calls itself and no imports go round, so each callee has its hash first. A shader is made again when its
  stage's hash changes, code when an export's does, and an example or `every` is tried again when its own does.
  [Bodies](../bootstrap/Compiler/Products/Bodies.cs) has it. What is made may depend on nothing else: functions and tables lie in the order in which they are reached.
- **Bodies travel.** An image has the code of all that its exports reach in other modules, as a program has, so it binds to none of them. A module
  keeps its functions behind its interface if it is raw, implements a declared interface, has a cell, calls foreign code or calls a module
  that keeps its own. The images that call it bind to it. Copying is done on PIR, where each formula has its rounding already, so a copied body
  gives what the call gave.
- [Build associations](channel.md) record image, interface and shader digests. No product embeds `source_hash` or
  `compiler_id`. The cache key identifies the build inputs independently of the resulting bytes.
- **Interfaces** (`PUCKIFC` version 13) hash the module name followed by a byte: 1 where the module is raw, 2 where it
  implements a contract, 4 where that one is raw, a platform's, and 8 where it has number inputs, which stand last with what they begin as. An implementation has the functions of its contract and its own inputs, and
  is bound by the hash of the contract alone. Interfaces include all types an export depends on (even from other modules), their defining modules, exported
  constants, ordered signatures, effects and what a function uses that no shader has. An export's position gives
  its ordinal. A function for several types has none: the interface has its group and what it takes, gives and does for each type,
  its body was checked for all of them where it stands, and a caller copies the version that it calls as any body that travels. A declared interface hashes its declaration alone, including its name. Implementers
  bind by that hash and must match function order and signatures and permitted effects. Composition
  binds to the unique instanced implementation (`W012`), and mapping checks the interface hash (`PKM22`).

Composition also needs state layouts and pass metadata.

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
| present schema | `SHA-256(tag("puck.present.v1") ‖ present section)` | present slots (`layout.md` §10) and frame program |

Kind, OS, entry block and run ordinal must agree (`PLN03`). A node plan has zero seats, ports and exports.
Its present section contains three zero `u32` words.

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

Block and code indices start at zero. Preserve composer order and bind slots in image import order. Use
`0xFFFFFFFF` for block 0's code and any absent tick or migrate ordinal. Sorted keys use strict byte order.
Block keys and all their `was` entries must be distinct (`PLN09`). Blocks cannot overlap or leave the arena
(`PLN05`). The composer starts instances at 64 or later even when `_world` is empty.

### The present and budget sections

```
u32     present size        the present block's size (spec/layout.md §10)
u32 n   present fields      {u32 from, u32 to, u32 length}, strictly sorted by 'to'
u32 n   frame programs      {u32 target, D program}, sorted by target (v1: target 1, SPIR-V; empty when headless)
```

See [budget section](budget.md#2-the-plans-budget-section).

## 3. Arena, blocks and what an instance sees

```
arena digest = SHA-256(tag("puck.arena.v1") ‖ u32 arena size ‖ u32 n ‖ (str key ‖ D layout ‖ u32 offset ‖ u32 size)*n)
```

Hash blocks in plan order. Equal digests allow an identity copy.
Block sizes match their layouts. Read and write tables list arena offsets
in interface order. Reads must land in `_world` or an earlier scheduled
block (`PLN07`, `PLN08`).

Seats and complete [port states](input.md#5-ports) including padding must
fit `_world`. Seat lengths fit `u16`. Exports fit the arena. Sampled ports
have capacity one and read the aligned record matching their descriptor.
Event ports require positive capacity (`PLN16`). Reads and writes point
to inbound and outbound headers respectively.

## 4. One tick, in order

Use the running plan’s schedule for each tick, including replay.
1. If `TickInput_t` proposes a switch to plan `B`, run §6's migration in a fresh arena and adopt `B`. On a
   refusal (`PLN20`), keep the running plan, drop `TickInput_t`'s `B`-indexed records for neutral input, and report
   (`spec/input.md` §6).
2. Save the previous present half from the chosen arena. Stage each `prev` copy from the chosen arena into a copy of `_world`. Check the result against the world layout before committing it.
3. Apply the sealed input to `_world` (`input.md` §5), or neutral input on refusal.
4. In schedule order call `begin(self, env)` for the instances named by §6
   at tick 1 or on a successful switch. Then call each available `tick(self, env)`
   in schedule order. The schedule follows world declaration order.
5. Hash the arena and extend the chain with the plan that ran and the original sealed input, even on refusal.
6. Publish the current present half with the previous half (`layout.md` §10).

## 5. Present fields

Each field that a pass shows copies `length` bytes from arena offset `from` to present offset `to`. Both ranges must fit (`PLN08`).

## 6. Migration programs

Validate each destination against the candidate arena and each read against the read-only predecessor before
executing any op (`PLN11`). Include whole occupancy words for `shrink` and the old block for `call`. Zero gaps
and apply candidate defaults. Each program has one `u32` count (§2) followed by that many ops in order.
Each op begins with a `u8` opcode and three zero bytes.

| Op | Payload | Effect |
|---|---|---|
| 1 `copy` | `u32 from, u32 to, u32 length` | copies old bytes into the new arena |
| 2 `sext` / 3 `zext` | `u32 from, u32 to, u32 count, u8 from_size, u8 to_size, u16 0` | sign- or zero-extends `count` integers from `1, 2, 4, 8` bytes to a wider `2, 4, 8, 16` |
| 4 `shrink` | `u32 old_pool, u32 old_capacity, u32 new_capacity` | refuses at the switch tick if any slot `≥ new_capacity` is live |
| 5 `nullh` | `u32 first, u32 count, u32 stride, u32 limit` | zeroes handles at `first + k × stride` (`0 ≤ k < count`, `stride ≥ 8`) whose index is `≥ limit` |
| 6 `seed` | `u32 to, str instance_key, str field_path` | seeds a newly added stream (`spec/arithmetic.md` §4) |
| 7 `call` | `u32 new_block, u32 old_offset, u32 old_size` | calls `migrate(old, new, env)`; return 1 refuses the switch (`PLN20`) |
| 8 `begin` | `u32 new_block, u32 ordinal` | the block's instance begins in this tick, by the function at `ordinal` of its image |
| 9 `unless` | `u32 from, u32 size, u64 number, u32 ops` | skips the next `ops` ops unless the old arena has this number in `1, 2, 4, 8` bytes at `from` |
| 10 `put` | `u32 to, u32 length, bytes` | writes the bytes into the new arena |
| 11 `repeat` | `u32 count, u32 from_stride, u32 to_stride, u32 ops` | runs the next `ops` ops `count` times, each a stride further in both arenas. None of them is a `repeat`, and no `unless` skips past its end |
| 12 `hold` | `u32 to, u32 count, u8 size, u8 flags (1 signed, 2 whole), u8 kind, u8 0, bytes[size] low, bytes[size] high, str path, str range` | brings `count` numbers of the new arena into `low` to `high`, each to the nearest end |
| 13 `gone` | `u32 from, u32 count, u32 kept, str path, u32 length, bytes` | changes nothing. Counts the old elements that are not these bytes, with which they began |

`hold` and `gone` are only in a plan of `puckc run`, and `puck-channel release` refuses them. After a switch
the world's log has a line for each path whose numbers were held or whose elements were something:
`Keys/left: 1450 held at 600`, `Bodies/hp: 3 held in 0..=100`, `Bodies/body: 2 behind the first 6 are gone`.

Derive steps per block (`layout.md` §7). Where a block's layout changes and its module has a `migrate` that is not
done, emit its `call` after that block's derived writes and handle clearing. A different arena digest without a migration entry fails at prepare (`PLN10`).
For node arena reuse see [ABI §6](abi.md).

An entry without ops whose `from` is `SHA-256(tag("puck.migrated.v1") ‖ str block key ‖ the migrate's tokens, a space
between each two)` says that the block is done with this `migrate`: it went through it, or began after it. Every plan
has one for each block whose module's text has a `migrate`. Only the composer reads it.

The zero-digest entry lists all `begin` functions in block order. It supplies
the ordinals for mapping and the list for tick 1. A predecessor entry lists
only newly added instances’ `begin` operations, after their seeds.

## 7. What compose refuses

A truncated plan gives `PLN01` and noncanonical bytes give `PLN99`. An invalid code index or cycle gives `PLN06`.

## Example of a build key

For module `shape`, hashing the text `module shape` with one trailing LF gives
`source_hash = 24c6b1e7df1643390664247059f494f0921b6c4baab524f5f2b4c8cb415fef42`.
Omitting that LF gives `f25d659084634b76967f0001ebec680081ab827bb59e51525e979719421219f8`.

Use the first hash, `SHA-256(ASCII "a compiler")` for `compiler_id`, target `x86-64-v3+spirv-1.6`,
empty options and no imports. The build key is `5938c1d554dd2bf2c4d81722c96402d1ece4cb5f8e80515ff1eb6f741f32d4c4`.
