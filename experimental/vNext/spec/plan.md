# Plan

Nodes switch immutable [world and node plans](../bootstrap/Formats/Plan.cs) at tick boundaries.

## 1. Products and their keys

```
source_hash = SHA-256(tag("puck.source.v1") ‖ str module name ‖ u64 length ‖ UTF-8 text)
compiler_id = SHA-256(tag("puck.compiler.v1") ‖ u32 n ‖ (str library ‖ u64 length ‖ code)*n)
build_key   = SHA-256(tag("puck.build.v1") ‖ source_hash ‖ compiler_id ‖ str target ‖ str options ‖
                      u32 n ‖ (str name ‖ hash)*n)
target      = "x86-64-v3+spirv-1.6"
options     = ""   (v1)
```

**Module text.** From `module` through the last item, separate tokens with
one LF where a line begins and one space elsewhere. End with LF. Normalize
CRLF inside tokens to LF. Omit comments and `example`, `property` and `workload`
blocks. If either side of a skipped block had a line break, keep one LF between
the remaining tokens.

**Compiler identity.** Include `puckc` and all transitively referenced
`Puck.*` assemblies, sorted by ordinal name without `.dll`. Hash all file
bytes with the COFF timestamp, 16-byte module ID, debug directory and
each range it points to zeroed. A missing assembly prevents identification.

**Build dependencies.** Append name and digest pairs in this order.

1. `implements <Interface>` or `implements platform <Interface>` with the
   declared interface hash, if applicable.
2. For `migrate`, `old` with the predecessor layout hash when compiling
   against old state. Use `migrated` with a zero digest for a completed
   migration or a build without a predecessor.
3. Each distinct [checker query](../bootstrap/Compiler/Front/Doors.cs)
   in first-use order, excluding `example`, `property` and `workload` blocks. `Module.name` hashes the interface
   restricted to that name, including a function’s floating-point overload.
   `Module.` selects the module alone, `Module.*` its entire interface and
   `Module.?` its presence (SHA-256 of ASCII `?` if present, zero otherwise).
   Queries for function bodies use the rule below.
4. `Module.name()` for each imported Puck function called, in import
   order. Use the function hash for a copied body, SHA-256 of the text
   `<binding hash> <function hash>` for a bound body and the binding
   hash alone for a declared interface.

**[Number inputs](lang.md#8-worlds).** Substitute defaults before comparing
module instances. Equal values share an image.
Nondefault values specialize the image and shaders, keeping the module’s
interface and check.
Reuse the build formula with the module’s build key as `source_hash`,
zero `compiler_id` and one pair, `given` and the SHA-256 of the UTF-8
values. Write raw lanes as unsigned decimal integers, comma-separated
within each input and space-separated between inputs in declaration order.

**[Function hash](../bootstrap/Compiler/Products/Bodies.cs).** Hash the UTF-8
module name, LF, [PIR text](pir.md) and one `name hash` line ending in LF
per referenced function or table in first-use order. Hash callees first.
Emit functions and tables in traversal order.

**Bodies travel** as PIR into each image that reaches them. Bind instead
if the defining module is raw, implements an interface, has a cell, calls
foreign code or calls another such module. [Build associations](channel.md)
record image, interface and shader digests. Products embed neither
`source_hash` nor `compiler_id`.

**[Interface](../bootstrap/Compiler/Products/Interface.cs).** In `PUCKIFC`
version 13 the module name precedes a flags byte (1 raw, 2 implements a
contract, 4 raw contract, 8 number inputs, 16 lane parameters, 32 `asker` parameters, 64 scripts). Include dependent types and
their defining modules, inputs, ordered signatures, effects, shader
restrictions and exported constants. Number inputs come last with their
defaults. Export position gives the ordinal. [Functions for several types](lang.md#functions-for-several-types)
record a type parameter name and per-version signatures and effects instead of an ordinal.
With flag 16, each also records its lane parameter name and each version’s lane count.
With flag 32, each function records the index of its `asker` parameter plus 1, or 0. With flag 64, a list of the exported scripts
follows the exports in the same form. They have no ordinal of their own.

An implementation has its own inputs but binds by the declared interface
hash, including the interface name. Match function order, signatures and
permitted effects. Composition selects the unique module instance
implementing the interface (`W012`). Mapping checks its hash (`PKM22`).
Composition also requires state layouts and pass metadata.

### What a function relies on

Append one [dependency record](../bootstrap/Compiler/Products/Relied.cs)
per function, `tick`, `begin`, `migrate`, entry and shader stage in that
order. Sort each record by question. `Module.name` gives the local or
imported interface entry including ranges, facts and effect. `Module.name()`
gives the imported body hash from step 4.

```
relied name = SHA-256(tag("puck.relied.v1") ‖ compiler_id ‖ u32 n ‖ (str question ‖ D answer)*n)
```

Every call needs a declaration record and every imported body needs its
hash (`PIR14`). Generated functions use their origin’s record. Imported
constants, tables and types enter the image key through checker queries.
A `property` samples behaviour and cannot justify a proof.

### Pieces of a function

[Sessions](../bootstrap/Compiler/Products/Pieces.cs) may reuse work only
when a clean build would produce the same diagnostics, keys and images.
Source positions never enter the key. Reattach statement marks after a move.

| Piece | What must agree |
|---|---|
| Checked body and lowered PIR | Body text, declaration context and referenced names, including missing names. Repeat imported queries. For `begin` and `tick` include state, inputs and random sources. |
| Inlined PIR | Module name, original PIR, callee digests, call counts and emission decisions. Replay inlining decisions and charge replaced calls. |
| Machine code | Calling convention, inlined PIR, external signatures, table types and values, cells, inbound conventions and effects. |

Recheck bodies with diagnostics or calls evaluated for constants. A callee
body can change a constant without changing the signature. Resolve effects,
recursion and test restrictions after checking all bodies. Recheck passes
and `migrate` with their module.

Build both [instruction sets](abi.md#1-the-puck-abi) from the same checked
and inlined PIR. Share target-independent code. Omit the second image when
identical. Processor choice belongs to the launcher, so plans, recordings
and saves remain portable. Reference prices and call records use ISA 1.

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
u32     arena size          a multiple of 64 (spec/layout.md §6)
u32     entry block         node plans: module instance exporting 'run' and workers; world plans: 0xFFFFFFFF (PLN03)
u32     run ordinal         node plans: ordinal of 'run' in that image; world plans: 0xFFFFFFFF (PLN03)
u32 n   code table          n mapped bindings (spec/image.md §4; acyclic, PLN06):
          u32 k, {u32 isa, D image}[k]          ISA 1, then ISA 2 where its code differs; both share one interface
                                                and the slots below
          u32 m, {u32 target, u32 ordinal}[m]   per import: code index, 0xFFFFFFFF/0 cell, or 0xFFFFFFFE/0 platform
u32 n   blocks              block 0 '_world' at offset 0 (no code or exports), then module instances at 64-aligned offsets:
          str key, u16 w, str was[w], D layout, u32 offset, u32 size, u32 code, u32 tick, u32 migrate,
          u32 n, u32 input[n] (TickEnv.input offsets)
u32 n   schedule            each module instance block index once, in tick order (§4, PLN07)
u32 n   prev copies         {u32 from, u32 to, u32 length}: arena copies into '_world' before each tick
u32 n   seats               {str key, D command layout, u32 offset in '_world'}, sorted by key
u32 n   ports               {str key, D record layout, u32 offset, u32 size, str source}, sorted by key
u32 n   exports             {str key, D record layout, u32 offset, u32 size}, sorted by key
u32 n   asks                {str key, D question layout, D answer layout, u32 offset, u32 places, u32 stride,
                             u32 question at, u32 answer at, u16 new (1 if each question starts a world),
                             str source}, sorted by key; the last two offsets count from the record
u32 n   answers             {str key, D question layout, D answer layout, u32 block, u32 ordinal, u16 askers,
                             u16 later (1 for a script, which answers when it returns), u32 offset,
                             u32 stride, u32 answer at}, sorted by key; one row of `stride` bytes for each asker (PLN16)
u32 n   migrations          {D from (predecessor arena digest), u32 n, ops[n] (§6)}, sorted by 'from'
```

Block and code indices start at zero. Preserve composer order and bind slots in image import order. Use
`0xFFFFFFFF` for block 0's code and any absent tick or migrate ordinal. Sorted keys use strict byte order.
Block keys and all their `was` entries must be distinct (`PLN09`). Blocks cannot overlap or leave the arena
(`PLN05`). The first module instance starts at 64 or later even for an empty `_world`.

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
Block sizes match their layouts. Input tables list arena offsets
in interface order. Inputs must land in `_world` or an earlier scheduled
block (`PLN07`, `PLN08`).

Seats, [ports, asks and rows of answers](input.md#5-ports) including padding must
fit `_world`. Seat lengths fit `u16`. Exports fit the arena. A port and its export have
the layout of the exported type `T`, not of `T?`. An ask and its answer have the layouts
of the optional question and answer. A type that is no struct stands in a struct whose only
member is `value`, or `places` for an array. `source` is `World.export`. The input of a port points to its optional
record, and that of an ask to the record after the world.

An answer's `ordinal` names an entry `fn(ptr,ptr,ptr,u32)` that the compiler adds after the
exports of a module, one for each function with an `asker` parameter. It takes the state of
the block, the question, the place of the answer and the row, and runs the function. After these entries
comes one for each exported script, `fn(ptr,ptr,ptr,u32) -> bool`. With a question it starts the script. With a null
question it writes the optional answer, and returns whether the script still runs.

## 4. One tick, in order

Use the running plan’s schedule for each tick, including replay.
1. **Switch** to a prepared plan `B` before sealing the input: run §6's migration from the arena of the last tick into a
   fresh one and adopt `B`. The input of the next tick names `B`, and until then the other worlds and saves see
   the migrated state. On a refusal (`PLN20`) keep the running plan and arena, report (`spec/input.md` §6) and seal
   an input without a switch. The worlds of one edit run their migrations at one instant, and adopt their plans only
   if all of them succeed.
2. Save the previous present half from the arena. Stage each `prev` copy from the arena into a copy of `_world`. Check the result against the world layout before committing it.
3. Apply the sealed input to `_world` (`input.md` §5).
4. In schedule order call `begin(self, env)` for the module instances named by §6
   at tick 1 or on a successful switch. Decide the questions of the input. Then call
   each available `tick(self, env)` in schedule order. The schedule follows world
   declaration order. A `tick` goes on with the module's [scripts](lang.md#scripts) that are due after its block.
5. Keep the answer of a [script](input.md#asking-for-a-function) that returned, and number the new questions. Hash the arena
   and extend the chain with the plan that ran and the sealed input.
6. Publish the current present half with the previous half (`layout.md` §10).

### Loops on several cores

The [split](pir.md#39-steps-on-several-cores) must preserve the exact
one-core result. Admit plans at one-core cost. Each iteration reads only
initial data and its own writes. Carry only counters, supported reductions
or the last iteration’s value. Allocate per-iteration scratch inside the loop.

With early exit, later iterations may already have run. Hide their writes
in scratch and derive offsets directly from the loop index. An independent
counter may be in bounds only because an earlier iteration exits.

[Both targets](../bootstrap/Compiler/Products/Splitting.cs) use the baseline
price to choose splits so their function sets agree. Fall back to serial
execution for overlapping buffers or at most two ranges. See [ABI §8](abi.md#8-a-loop-on-several-cores).

### A tick that fails

A [fault](abi.md#9-a-fault-in-the-code-of-a-world), invalid input or invalid
`prev` copy stops that world at its last completed tick. Peers finish their
ticks. From the next instant its samples are absent and questions wait.

- Seal all inputs before any world ticks. Save between instants. Publish
  frames, chain, hash and tick number only after completion.
- Keep a recovery copy using [page hashes](layout.md#9-the-state-hash).
  After a fault, wait for all ticks and check every arena. A broken proof
  can let one world write into another. Restore changed pages. If both
  copies are damaged, stop the affected world until restart from a save
  (`NOD31`). This check cannot detect every concurrent write or writes
  outside arenas.
- Failure on the first tick of a new plan restores the predecessor plan
  and state. A migration fault rejects the whole edit before any switch.
- A changed plan retries on the next instant. An unchanged plan retries
  after all changed worlds complete a tick. Peers see it again after success.

On a stop, save all worlds and store the failed input with the cause.
Live runs can wait for edits while a stopped world remains recoverable.
Counted runs end when no world plays. A player exits if the watched
world stops. See [scheduler](../src/node/scheduler.puck).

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
| 2 `sext` / 3 `zext` | `u32 from, u32 to, u32 count, u8 from_size, u8 to_size, u16 0` | sign- or zero-extends `count` integers from `1, 2, 4, 8, 16` bytes to a wider `2, 4, 8, 16, 32` |
| 4 `shrink` | `u32 old_pool, u32 old_capacity, u32 new_capacity, str path` | refuses at the switch tick if any slot `≥ new_capacity` is live |
| 5 `nullh` | `u32 new_block` | zeroes each handle in the new block whose index its pool has no more, wherever the layout holds one: in structs, arrays, live members and the payload that an enum has |
| 7 `call` | `u32 new_block, u32 old_offset, u32 old_size` | calls `migrate(old, new, env)`; return 1 refuses the switch (`PLN20`) |
| 8 `begin` | `u32 new_block, u32 ordinal` | calls `ordinal` in the module instance’s image at the start of this tick (§4) |
| 9 `unless` | `u32 from, u32 size, u64 number, u32 ops` | skips the next `ops` ops unless the old arena has this number in `1, 2, 4, 8` bytes at `from` |
| 10 `put` | `u32 to, u32 length, bytes` | writes the bytes into the new arena |
| 11 `repeat` | `u32 count, u32 from_stride, u32 to_stride, u32 ops, u32 living` | runs the next `ops` ops `count` times, each a stride further in both arenas. Unless `living` is `0xFFFFFFFF`, it is where the old arena has the occupancy of a pool, and only live slots take part. None of them is a `repeat`, and no `unless` skips past its end |
| 12 `hold` | `u32 to, u32 count, u8 size, u8 flags (1 signed, 2 integer), u8 kind, u8 0, bytes[size] low, bytes[size] high, str path, str range` | clamps `count` new values to `low..=high` |
| 13 `gone` | `u32 from, u32 count, u32 kept, str path, u32 length, bytes` | counts discarded elements differing from their initial `bytes`, without writing. `kept` is 0 for a script that stops |
| 14 `mend` | `u32 to, str path, str says, u32 length, bytes start, u32 length, bytes facts` | if a struct at `to` breaks one of its `facts` ([as in its layout](layout.md)), gives every member that any of them names the value it has in `start` |

Opcode 6 is unused. Only `puckc run` emits `hold`, `gone` and `mend`. After a switch, log each path
with clamped values, discarded nondefault elements or structs that started over. `puck-channel release`
refuses these operations.

A world that is composed again without a change keeps its plan, although a new one would name
the memory beside its predecessor. Nothing then switches on a resume or after an edit of comments.

For each block, [derive writes](layout.md#7-zeroing-and-what-migrations-derive)
and clear handles before `call`. Emit `call` only for a layout change with
a pending `migrate`. New module instances start at defaults. A changed
arena digest without a migration entry fails at prepare (`PLN10`).
See [node arena reuse](abi.md#6-gates-and-retirement-epochs).

For each block whose module contains `migrate`, emit an empty entry with
`from = SHA-256(tag("puck.migrated.v1") ‖ str block key ‖ UTF-8 migrate tokens)`.
Separate tokens with one space. Only the composer reads this marker.
It records that the block ran that migration or began with it already present.

The zero-digest entry lists all `begin` functions in block order for mapping
and tick 1. A predecessor entry lists only new module instances’ `begin`
operations.

## 7. What compose refuses

Check [plan structure](../bootstrap/Formats/Plan.cs) before resolving images.
Reject truncated or noncanonical bytes, unknown indices, cyclic bindings,
overlap, out-of-bounds copies and schedules that read later blocks.
