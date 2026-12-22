# Plan

The [composer](../src/compiler/composer.puck) writes immutable plans with
[Blueprints](../src/std/blueprints.puck). [Plan.cs](../bootstrap/Formats/Plan.cs)
and the [node](../src/node/plans.puck) read the same bytes. A switch takes effect at a tick boundary.

## 1. Products and their keys

```
source_hash = SHA-256(tag("puck.source.v1") ‖ str module name ‖ u64 length ‖ UTF-8 text)
compiler_id = SHA-256(tag("puck.compiler.v1") ‖ u32 n ‖ (str library ‖ u64 length ‖ code)*n)
build_key   = SHA-256(tag("puck.build.v1") ‖ source_hash ‖ compiler_id ‖ str target ‖ str options ‖
                      u32 n ‖ (str name ‖ hash)*n)
target      = "x86-64-v3+spirv-1.6"
options     = ""   (v1)
```

[Normalize module tokens](../bootstrap/Compiler/Products/Build.cs) from the start of the
declaration through its last item. Drop comments, examples, properties and workloads.
Separate tokens with LF across a line break and a space otherwise. Preserve a break on
either side of an omitted block. End with LF and normalize CRLF to LF.

For [compiler identity](../bootstrap/Compiler/Products/Identity.cs), take `puckc` and
transitive `Puck.*` assemblies in ordinal name order without `.dll`. Clear the
COFF timestamp, module ID, debug directory and data it points to. If the files cannot
be read or no longer match the loaded assemblies, the fallback hashes the runtime
description and loaded names and module IDs. This digest can vary between builds.

[Build dependencies](../bootstrap/Compiler/Products/Session.cs) enter in this order.

1. `implements [platform] <Interface>` carries the declared interface hash.
2. An outstanding migration contributes `old` with the predecessor layout
   hash. A completed one contributes `migrated` with a zero digest. So does
   a migration with no predecessor when producing a build.
3. Distinct [checker queries](../bootstrap/Compiler/Front/Doors.cs) follow first use.
   `Module.name` includes the float overload. `Module.` asks about the module,
   `Module.*` about the whole interface and `Module.?` about existence
   (SHA-256 of `?` if present, zero otherwise). A constant can depend on a body.
4. Each external Puck call in the module's external table contributes `Module.name()`.
   Its value is the function hash for a copied body, SHA-256 of the UTF-8 text
   `bindingHash functionHash` for a bound body or the binding hash for a declared interface.
5. Append the function records below.

[Number inputs](lang.md#8-worlds) use effective defaults. Equal inputs share code.
For a specialization, use the base build key as `source_hash`, zero `compiler_id`
and one dependency, `given`. Hash the UTF-8 unsigned decimal raw lanes, with commas
between lanes and spaces between inputs in declaration order.

[Function hashes](../bootstrap/Compiler/Products/Bodies.cs) cover the module name,
LF, printed [PIR](pir.md) including the function's push block, then `name hash\n`
per dependency in first-use order. The module name appears in fault messages.
For a recursive cycle, leave internal hashes blank and hash the concatenated
records in module order. Hash `name cycleHash` for each member.

Bodies travel into callers unless the module is raw, implements an interface, has a
cell or calls code whose body cannot travel. [Build associations](channel.md)
map keys to products. Images carry neither source hash nor compiler ID.

[PUCKIFC v13](../bootstrap/Compiler/Products/Interface.cs) writes the module name,
a flags byte, dependency-ordered types, inputs, exports, optional scripts, generics,
exported type indices, constants and optional number inputs with defaults.
Flags mark raw (1), implementation (2), raw contract (4), numbers (8), lane parameters
(16), asker parameters (32) and scripts (64). Implementations bind by interface hash.

Export order gives ordinals. Each entry carries the name, signature, parameter and
result types, effect, positional flag, names, shader restriction, facts and retained views.
A byte counts the views (255 means all). Each uses four bytes for `Of, Deep, Into, At`.
Flag 32 adds the asker index plus one, or zero for none. Generics record a type
parameter and entries per version. Flag 16 adds the lane parameter and counts.

### What a function relies on

[Relied](../bootstrap/Compiler/Products/Relied.cs) sorts each function's questions by
ordinal name. `Module.name` covers a callee's signature, ranges, facts and effect.
`Module.name()` covers an imported body. Records follow functions in declaration
order, then tick, `begin`, `migrate`, entry and shader stages.

```
relied name = SHA-256(tag("puck.relied.v1") ‖ compiler_id ‖ u32 n ‖ (str question ‖ D answer)*n)
```

A missing dependency gives `PIR14`. Generated functions use their source
function's record. A property supplies no proof to a caller. A `prove` instruction
belongs to the caller's PIR and contributes to its machine key.

### Pieces of a function

A [checked body](../bootstrap/Compiler/Front/Checker.Kept.cs) can survive an
edit if its text and local meanings match and imported queries still give
the same answers. Bodies with diagnostics or compile-time calls are excluded.
[Cached machine code](../bootstrap/Compiler/Products/Pieces.cs) depends on
the calling convention, PIR and referenced symbols. Source positions can move,
so cached statement offsets must follow the new instruction marks.
See [reuse across processes](../bootstrap/Compiler/README.md#what-the-next-process-finds).

Both [targets](abi.md#1-the-puck-abi) share import order, state layout,
saves and recordings. [Tier](../bootstrap/Compiler/X64/Tier.cs) selects instructions.
The emitter uses 32-byte vectors on both because it supports few EVEX forms.
Identical images need only ISA 1 in the code table.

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
| plan hash | all bytes of the plan | `TickInput` switch, chain ([`input.md`](input.md)), manifest |
| `sim_plan` | `SHA-256(tag("puck.simplan.v1") ‖ u32 kind ‖ u32 os ‖ sim section)` | state hash ([`layout.md` §9](layout.md#9-the-state-hash)) |
| present schema | `SHA-256(tag("puck.present.v1") ‖ present section)` | present slots ([`layout.md` §10](layout.md#10-present-blocks-and-snapshot-tags)), frame program |

Kind, OS, entry block and run ordinal must agree (`PLN03`). The composer
emits no seats, ports, exports, asks or answers for a node and writes three
zero words for its present section. `Plan.Validate` does not enforce all those zeros.

### The sim section, in order

```
str     family              world name, or 'node'
u32     rate                ticks per second, dividing 50,400 (PLN04)
u32     arena size          a positive multiple of 64 (spec/layout.md §6)
u32     entry block         node plans: module instance exporting 'run' and workers; world plans: 0xFFFFFFFF (PLN03)
u32     run ordinal         node plans: ordinal of 'run' in that image; world plans: 0xFFFFFFFF (PLN03)
u32 n   code table          n mapped bindings (spec/image.md §4; acyclic, PLN06):
          u32 k, {u32 isa, D image}[k]          ISA 1, then ISA 2 where its code differs; both share one interface
                                                and the slots below
          u32 m, {u32 target, u32 ordinal}[m]   per import: code index, 0xFFFFFFFF/0 cell, 0xFFFFFFFE/0 platform,
                                                or 0xFFFFFFFD/0 split (CodeSlot.Split)
u32 n   blocks              block 0 '_world' at offset 0 (no code or exports), then module instances at 64-aligned offsets:
          str key, u16 w, str was[w], D layout, u32 offset, u32 size, u32 code, u32 tick, u32 migrate,
          u32 n, u32 input[n] (TickEnv.input offsets)
u32 n   schedule            each module instance block index once, in tick order (§4, PLN07)
u32 n   prev copies         {u32 from, u32 to, u32 length}: arena copies into '_world' before each tick
u32 n   seats               {str key, D command layout, u32 offset in '_world', u32 places (0 for one record that is not
                             optional), D layout of the record of one place, u32 offset of the marks of its
                             players, u32 answer whose askers bring players here (or 0xFFFFFFFF),
                             u32 offset in that optional answer of the byte that is 0 if the player stays (PLN16)}, sorted by key
u32 n   ports               {str key, D record layout, u32 offset, u32 size, str source}, sorted by key
u32 n   exports             {str key, D record layout, u32 offset, u32 size}, sorted by key
u32 n   asks                {str key, D question layout, D answer layout, u32 offset, u32 places, u32 stride,
                             u32 question at, u32 answer at, u16 new (1 if each question starts a world),
                             u32 key at, u32 key size (zero for an unkeyed ask and required zero with new), str source},
                             sorted by key. Question and answer offsets start at the record, key at the question.
u32 n   answers             {str key, D question layout, D answer layout, u32 block, u32 ordinal, u16 askers,
                             u16 later (1 for a script, which answers when it returns), u32 offset,
                             u32 stride, u32 answer at}, sorted by key; one row of `stride` bytes for each asker (PLN16)
u32     rest                quiet seconds before a keyed world can sleep (spec/input.md §5),
                             or 0 without a key
D       before              the plan that this one was composed against, or zero (§6)
u32 n   migrations          {D from (predecessor arena digest), u32 n, ops[n] (§6)}, sorted by 'from'
```

Indices start at zero. `0xFFFFFFFF` marks absent code, tick or migration.
Sorted keys increase strictly. The node compares UTF-8 bytes and the C#
reader compares UTF-16 code units. They agree on ASCII keys.
Block keys and `was` lists must be distinct
(`PLN09`). Blocks fit the arena without overlap (`PLN05`). The composer
starts the first instance at or beyond byte 64 even when `_world` is empty.

A [seat that receives players](input.md#where-a-player-is) is the only seat
for its answer. The answer is immediate and has one asker per seat place.
Total ask places and total answer rows each fit a `u16` in tick input (`PLN16`).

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
Hash blocks in plan order. Inputs point into `_world` or an earlier scheduled
block (`PLN07`, `PLN08`). Seats, [ports and question rows](input.md#5-ports)
fit `_world`. Seat lengths fit `u16`. Exports fit the arena.

Ports and exports use layout `T`. Questions and answers use optional layouts.
A wrapper for a non-struct uses the field `value`, or `places` for arrays.
`source` names `World.export`.

Answer entries follow module exports. An `asker` function takes
`(ptr state, ptr question, ptr answer, u32 row)`. A script takes the same
arguments and returns `bool`. A non-null question starts it. A null question
collects the optional answer and returns the running flag.

## 4. One tick, in order

The [scheduler](../src/node/scheduler.puck) seals every input at an instant
before any world ticks. Otherwise ports could read a peer's new state.
Each world follows this order even on replay.

1. Switch to the prepared plan before sealing input. Migrate into a fresh arena
   unless the worker already did so. On `PLN20`, keep the running plan and arena,
   [report refusal](input.md#6-prepare-switch-and-report) and seal without switching.
   Co-edited worlds switch atomically.
2. Stage `prev` copies in a copy of `_world` and validate it. If a present slot is
   free, copy the previous half before committing the staged bytes.
3. Apply [sealed input](input.md#5-ports) to `_world`.
4. Run all due `begin` calls in schedule order, decide arrived questions, then run
   scheduled ticks with their due [scripts](lang.md#scripts).
5. Collect script answers, number new questions, hash the arena and extend the
   chain with the running plan and sealed input.
6. Publish [both halves](layout.md#10-present-blocks-and-snapshot-tags) if a slot
   was available. Readers can pin both spare slots. The tick still completes.
   Blending across a switch requires equal present schemas.

### Loops on several cores

Worlds can run concurrently. One thread runs each world's schedule.
A tick can split independent iterations across cores under
[PIR §3.9](pir.md#39-steps-on-several-cores) and [ABI §8](abi.md#8-a-loop-on-several-cores).

[Independence](../bootstrap/Compiler/Lower/Apart.cs) allows reads of pre-loop
state or the iteration's own writes. Carried values may count, reduce integers
or booleans with `+ - min max and or ^`, or retain the last write.
Per-iteration scratch belongs inside the loop. With `return` or `break`,
stage writes in a stack buffer and copy after the loop so later iterations
cannot commit. This case excludes carried counters.

[Splitting](../bootstrap/Compiler/Products/Splitting.cs) requires a bound of at
most 2²⁰ and an estimate of at least 40 µs on Zen 2 at that bound. Each range
targets 5 µs and at least 1/64 of the iterations. Overlap, a busy or absent
[helper team](../src/stub/team.puck), or `sat(to - from) / 2 <= grain`
keeps the loop on one core.

### A tick that fails

A [fault](abi.md#9-a-fault-in-the-code-of-a-world) or invalid input or `prev`
copy stops that world at its last completed tick. Other worlds continue.
Ports reading it return `none`. Questions wait.

The node backs up changed pages using [state digests](layout.md#9-the-state-hash).
On a fault it checks every live arena and restores changed pages. `NOD31` reports
a write to another world's state. This cannot detect writes outside the arenas
or corruption that triggers no fault.

A failed first tick rolls back the switch. A fault in `migrate` refuses the
joint edit. An accepted edit retries stopped worlds from their last good tick.
Unchanged worlds wait for changed worlds to finish one tick.

The node saves all worlds and the failed tick's sealed input. A live editor
can retry. Player mode exits with `NOD32` if the displayed world stops.
Servers continue. A fixed-tick run continues while any world can tick.

## 5. Present fields

Each field copies `length` bytes from arena offset `from` to present
offset `to`. Both ranges must fit (`PLN08`).

## 6. Migration programs

Before execution, check writes against the new arena and reads against
the read-only predecessor (`PLN11`). Zero gaps and apply the new defaults.
Each program starts with `u32 count`, then `count` operations. Each starts with a
[little-endian u32 opcode](../src/std/programs.puck) followed by its payload.

| Op | Payload | Effect |
|---|---|---|
| 1 `copy` | `u32 from, u32 to, u32 length` | copy old bytes to new arena |
| 2 `sext` / 3 `zext` | `u32 from, u32 to, u32 count, u8 from_size, u8 to_size, u16 0` | sign-/zero-extend `count` ints (`1,2,4,8,16` → wider `2,4,8,16,32`) |
| 4 `shrink` | `u32 old_pool, u32 old_capacity, u32 new_capacity, str path` | refuse switch if any slot `≥ new_capacity` is live |
| 5 `nullh` | `u32 new_block` | zero handles beyond their pool's new capacity |
| 7 `call` | `u32 new_block, u32 old_offset, u32 old_size` | call `migrate(old, new, env)`; return 1 refuses switch (`PLN20`) |
| 8 `begin` | `u32 new_block, u32 ordinal` | call `ordinal` at start of this tick (§4) |
| 9 `unless` | `u32 from, u32 size, u64 number, u32 ops` | skip next `ops` ops unless `1,2,4,8`-byte value at `from` equals `number` |
| 10 `put` | `u32 to, u32 length, bytes` | write literal bytes to new arena |
| 11 `repeat` | `u32 count, u32 from_stride, u32 to_stride, u32 ops, u32 living` | repeat next `ops` ops `count` times (if `living != 0xFFFFFFFF`, live pool slots only; no nested `repeat`, no `unless` escaping) |
| 12 `hold` | `u32 to, u32 count, u8 size, u8 flags (1 signed, 2 int), u8 kind, u8 0, bytes[size] low, bytes[size] high, str path, str range` | clamp `count` values to `low..=high` |
| 13 `gone` | `u32 from, u32 count, u32 kept, str path, u32 length, bytes` | count discarded non-default elements (`kept = 0` for stopped scripts) |
| 14 `mend` | `u32 to, str path, str says, u32 length, bytes start, u32 length, bytes facts` | reset fields named by broken `facts` to `start` |

Opcode 6 is unused. Only `puckc run` emits `hold`, `gone`, and `mend` (`puck-channel release` refuses them).
Unchanged recomposed worlds keep their existing plan.
[Derived writes](layout.md#7-zeroing-and-what-migrations-derive) and handle
clearing precede `call`. A pending `migrate` runs only on a layout change.

The composer sets `before` to the predecessor plan digest. Equal arena digests
allow a direct copy. Otherwise the plan needs a migration from the old arena.

A sleeping world, save, boot schedule or recording can span several edits.
The worker follows `before` backwards to the newest plan that accepts the
current arena, migrates a copy and repeats until it reaches the target.
Intermediate plans never tick or answer. Their new instances run `begin`
because the next migration can read those writes. A world that has never
ticked begins only on the final plan. The final plan runs its starts at the tick.

All steps form one switch. While waiting, ports read `none` and questions wait.
A failed step (`NOD34`), missing path (`PLN10`) or failed first tick preserves
the old save. The stopped world retries on the next edit. A repair must accept
the saved arena or one reachable from it. A running world continues on refusal.

See [arena reuse](abi.md#6-gates-and-retirement-epochs).
Blocks with `migrate` emit an empty marker entry with `from = SHA-256(tag("puck.migrated.v1") ‖ str block key ‖ UTF-8 migrate tokens)` (space-separated).
The zero-digest entry lists all `begin` operations in block order. It is
absent when empty. Predecessor programs start only new instances.

## 7. What compose refuses

A truncated section gives `PLN01`, noncanonical bytes `PLN99` and an invalid code index or import cycle `PLN06`.

## Example of a build key

Module `shape`: hashing `module shape\n` yields `source_hash = 24c6b1e7df1643390664247059f494f0921b6c4baab524f5f2b4c8cb415fef42` (without LF: `f25d659084634b76967f0001ebec680081ab827bb59e51525e979719421219f8`).
With `compiler_id = SHA-256("a compiler")`, target `x86-64-v3+spirv-1.6`, empty options, and no imports: `build_key = 5938c1d554dd2bf2c4d81722c96402d1ece4cb5f8e80515ff1eb6f741f32d4c4`.
