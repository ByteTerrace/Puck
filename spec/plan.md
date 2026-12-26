# Plan

A **plan** describes how to assemble and run a world or a node. It
identifies the code to load, assigns memory to each module instance,
orders the work in a tick and describes how to migrate existing state.

The [composer](../src/compiler/composer.puck) writes an immutable plan
with [Blueprints](../src/std/contracts/blueprints.puck). The
[node](../src/node/plans.puck) reads the same bytes. A live edit prepares
a replacement plan and switches to it at a tick boundary.

- For the file format and the hashes that identify its parts, see
  [§2](#2-the-plans-bytes) and [§3](#3-arena-layout-and-instance-access).
- For execution, including parallel loops and fault recovery, see
  [§4](#4-one-tick-in-order).
- For an upgrade from a saved or running world, see
  [§6](#6-migration-programs).

## 1. Products and their keys

An image, interface, layout or shader has a content name, the SHA-256
digest of its exact bytes. The compiler also needs a way to find a
previous build *before* producing those bytes. It uses [cache
keys](../src/std/kept/keptdigests.puck) derived from the inputs to each
build step.

### Module and code reuse

[Builds](../src/puckc/builds.puck) checks the cache at two levels.

1. **Module.** The key covers the compiler program, target system,
   effective [number inputs](lang.md#8-worlds), the reachable modules
   and all interfaces, in that order. With number inputs, it also includes
   the module's source text immediately after the numbers. Rechecking the
   source with different numbers can expose previously unused code.
   Equivalent input values share code.
2. **Image or shader.** If the module key is new, the compiler checks
   each image and shader separately. It combines the compiler and system
   with the [functions and data reachable](../src/compiler/reached.puck)
   from the product's entry points. For an image, the module name and
   the digests of the interfaces it exposes and calls also precede the
   code digest. Only a cache miss requires merging the modules to build
   that product.

The module key depends on the module's name and role in the program,
its interface, state layout, predecessor and `migrate` block, graphics
passes and the [code](../src/compiler/code_keys.puck) reachable from
its entry points. Functions that other modules can request are identified
by name.

For each reachable function, the code key includes a digest of its
instructions and records what each referenced name denotes. It omits
comments, source positions, private function names and local value names.
For images it also ignores declaration order. The grouping of parameters
into structs matters because a call passes each group together.

### Reuse within an image

Even when an image needs rebuilding, the compiler can reuse individual
functions from the previous build's cache. The [same mechanism](../src/puckc/README.md#what-a-save-does-again)
applies to linked programs.

Three [compiler passes](../src/compiler/kept_steps.puck) cache their
results. They inline functions, propagate information common to all
calls and pass large values by address. Each pass keys its work by the
input instructions, the instructions of any function it might inline
and the information it reads from other functions.

The cache keeps the instruction digest, referenced names, calls and
facts needed by later passes. If a pass needs the actual instructions,
it regenerates them from the earlier representation. The digest must
match the saved one.

The [machine code key](../src/compiler/kept_code.puck) covers the
resulting instructions and the information the code generator can read
about referenced functions, tables and system calls. The generator
sees only that information about the rest of the module. The cache
also holds estimates used to decide whether to split a loop across
cores. Each estimate depends on all the code reachable from a loop
iteration. Trial builds use the same function cache. See
[inlining decisions](#functions-inside-of-others) for the shared cost
estimates.

### Reference pages

Each [reference page](../src/puckc/referring.puck) has a cache key
covering its displayed content. Each function's [machine code listing
and timing estimates](../src/puckc/coded.puck) have a separate key.
Like an image key, this key covers reachable code. It also includes
private function and table names because the listing displays them,
the function's own text, possible constant values and the activity
recorded for that function in worlds.

### Function bodies and interfaces

The digest of a [body](../src/compiler/images.puck) covers the module name, LF and the
printed [PIR](pir.md) including the function's push block, and what it calls. The module
name appears in fault messages.

A function body can **travel** into a caller when the compiler can
include its implementation in the caller's module. A raw module, a
module implementing an interface or one containing a cell can't supply
traveling bodies. This restriction also applies transitively to modules
that call code whose body can't travel.

The [PUCKIFC v20 interface](../src/compiler/interfaces.puck) starts with
the module name after the magic and version, then a flags byte. Types
appear after their dependencies. Inputs, exports, optional scripts,
generics, exported type indices, constants and optional number inputs with
defaults follow. The final list describes memory relationships between
members of exported types. Implementations bind by interface hash.

| Flag | Meaning |
|---:|---|
| 1 | Raw module |
| 2 | Implements an interface |
| 4 | Raw contract |
| 8 | Number inputs |
| 16 | Lane parameters and lane counts for generic versions |
| 32 | Asker parameters |
| 64 | Scripts |

The order of exports assigns their **ordinals**, the numeric indices
used to call them. Each entry includes the name, signature, parameter
and result types, effect, positional flag, parameter names, shader
restriction and facts.

A byte counts the views the function may retain (255 means all). The
memory-effect rows follow this byte, then the individual retained views,
each encoded as four bytes (`of`, `deep`, `into`, `at`). With flag 32,
the entry ends with the asker parameter index plus one, or zero if absent.

Memory relationships are part of the interface hash. For an allocation,
`from_in` identifies it within the function. Two views with the same
source and allocation name may refer to the same memory. In a result,
depth 1 identifies a view at `into_in`. Depth 2 identifies a view at
`into_in` inside the data visible through the view at `into_at`.

Each generic records its type parameter and an entry for each version.
An untyped constant uses two integers in lowest terms. For example,
`0.3` and `0.3 + 0` produce the same interface.

### Instruction sets

Both [native targets](abi.md#1-the-puck-abi) share import order, state
layout, saves and recordings. See the [instruction tables](../src/compiler/instructions.puck)
for the available instructions. If both targets produce identical
images, only ISA 1 needs an entry in the code table.

## 2. The plan's bytes

The 32-byte header gives the kind, platform and lengths of three
consecutive sections. All sizes and offsets here are in bytes. See
[binary conventions](README.md#conventions) for integer order, strings
and digests.

```
off    size  field
0      8     magic 50 55 43 4B 50 4C 4E 01 ("PUCKPLN", version 1; PLN02)
8      4     kind: 1 world plan, 2 node plan (PLN03)
12     4     os (platform): 0 for a world plan; 1 Windows, 2 Linux or 3 a page of the web for a node plan (PLN03)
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

[PlanDigests](../src/std/contracts/plandigests.puck) computes the
simulation, presentation and [arena](#3-arena-layout-and-instance-access)
digests for the compiler, tools and node. These answer different
questions. For example, changing only the bytes of the budget section
changes the full plan hash while leaving the simulation and presentation
digests unchanged.

Kind, OS, entry block and run ordinal must agree (`PLN03`). The composer
emits no seats, ports, exports, asks, answers or data for a node and writes three
zero words for its present section. `Plan.Validate` does not enforce all those zeros.

### The sim section, in order

Each `u32 n` introduces a list of `n` entries. The code table describes
the mapped images and their imports. Blocks describe individual
instances. Several blocks can refer to the same code while owning
different state.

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
u32 n   data                {str key, u32 offset in '_world' of the 32 bytes of its digest}, sorted by key
u32     rest                quiet seconds before a keyed world can sleep (spec/input.md §5),
                             or 0 without a key
D       before              the plan that this one was composed against, or zero (§6)
u32 n   migrations          {D from (predecessor arena digest), u32 n, ops[n] (§6)}, sorted by 'from'
```

Indices start at zero. The sentinel `0xFFFFFFFF` marks absent code,
tick or migration entries. Sorted keys must increase strictly when
compared as UTF-8 bytes. Block keys and aliases in `was` must be distinct
(`PLN09`). Blocks must fit in the arena without overlapping (`PLN05`).
Even with an empty `_world`, the composer starts the first instance at
or beyond byte 64.

A [seat that receives players](input.md#where-a-player-is) must be the
only seat for its answer. The answer must be immediate and have one
asker per seat place. The total number of ask places and the total
number of answer rows must each fit in a `u16` because
[TickInput](input.md#2-tickinput) uses 16-bit counts (`PLN16`).

### The present and budget sections

```
u32     present size        the present block's size (spec/layout.md §10)
u32 n   present fields      {u32 from, u32 to, u32 length}, strictly sorted by 'to'
u32 n   frame programs      {u32 target, D program}, sorted by target (v1: target 1, SPIR-V; empty when headless)
```

The [budget section](budget.md#2-the-plans-budget-section) follows the
present section and ends the file.

## 3. Arena layout and instance access

The **arena** is the contiguous allocation containing the world's state.
Its digest describes the arrangement of the blocks. It is independent of
the current field values. A migration uses this digest to identify its
source layout.

```
arena digest = SHA-256(tag("puck.arena.v1") ‖ u32 arena size ‖ u32 n ‖ (str key ‖ D layout ‖ u32 offset ‖ u32 size)*n)
```

Hash blocks in plan order. An instance can read inputs in `_world` or a
block scheduled before it (`PLN07`, `PLN08`). Seats, [ports and question
rows](input.md#5-ports) must fit in `_world`. Seat lengths must fit in
a `u16`. Exports must fit in the arena.

Ports and exports use the layout of their value `T`. Questions and
answers use optional layouts. To describe a value that isn't a struct,
wrap it in a single field named `value`, or `places` for an array.
The `source` string identifies the export as `World.export`.

For [data](lang.md#data), the plan offset identifies a digest in
`_world`. When wiring the instance, the node points its input to a pair
of words after all the [execution environments](budget.md#3-cpu-memory-requirements).
The pair holds the address and length of the bytes named by the digest,
or two zeros if no data is supplied. A process-local address never
becomes part of a saved arena.

Answer entry points follow module exports. An `asker` function accepts
`(ptr state, ptr question, ptr answer, u32 row)`. A script accepts the
same arguments and returns `bool`. Pass a non-null question to start
it. Pass a null question to collect the optional answer and find out
whether the script is still running.

## 4. One tick, in order

The [scheduler](../src/node/scheduler.puck) follows this order during
live play and replay. **Sealing** fixes the complete input for a tick
so later activity can't change what it reads. [Seal the inputs of all
worlds due at the same instant](input.md#5-ports) before running any of
their ticks.

1. Switch to the prepared plan before sealing input. Migrate into a fresh arena
   unless the worker already did so. If `migrate` refuses, keep the running plan and arena,
   [report refusal](input.md#6-prepare-switch-and-report) and seal without switching.
   Co-edited worlds switch atomically.
2. Stage `prev` copies in a temporary copy of `_world` and validate the
   result. If a present slot is available, capture the previous half
   before committing those staged bytes.
3. Apply the [sealed input](input.md#5-ports) to `_world`.
4. Run all due `begin` calls in schedule order, decide incoming questions,
   then run the scheduled ticks and their due [scripts](lang.md#scripts).
5. Collect script answers, assign numbers to new questions, hash the
   arena and extend the [chain](input.md#3-the-chain) using the running
   plan and sealed input.
6. If the node acquired a slot, publish [both halves](layout.md#10-present-blocks-and-snapshot-tags).
   Interpolating across a switch requires matching present schemas.

### Functions inside of others

**Inlining** replaces a call with a copy of the called function's body.
The compiler initially decides which functions to inline using [limits
on size and call counts](../src/compiler/inliner.puck). The [cost
model](../src/compiler/invited.puck) can select additional calls. It
keeps all the choices made by the initial pass.

For each candidate, the model compares two versions of the caller, one
with the call and one with the body inlined. It uses ISA 1 on Zen 2 for
both images and all programs. The version with the call must cost more
than the inlined version by **both** 15% and one cycle, with a strict
inequality for each threshold.

- **Estimates.** Without observed branch and loop counts, use the more
  expensive path. Assume 20 elements where the length is unknown.
  Charge other calls for call overhead only.
- **Compilation work.** Evaluate cheaper candidates first. The work
  allowance is one sixteenth of the program size plus 4,096 steps.
  A call in a loop counts as half the work. Passing at least four
  arguments halves the weight again. This allows the model to consider
  most calls in a typical world but about one in 25 in a large program.
  Set `PUCK_KEPT=1` to see the count for a build.
- **Cache.** The code of the caller and callee identifies a comparison.
  All commands share these results, stored alongside the results for
  `=>` rules. The [seed](../bootstrap/seed/README.md) includes results
  for the library, node, launcher, compiler and worlds in the checkout.
- **Code size.** Allow growth of about 1% of the image or program plus
  1,024 bytes. If the copies won't all fit, prefer those that save the
  most cycles.
- **Checks.** `puckc check` uses the initial limits. `--invited` also
  enables the cost model's choices.

### Loops on several cores

Different worlds can run concurrently. One thread runs each world's
schedule. Within a tick the compiler can distribute independent loop
iterations across cores under [PIR §3.9](pir.md#39-steps-on-several-cores)
and [ABI §8](abi.md#8-parallel-loops).

**Independence.** An iteration may read [pre-loop state or its own
writes](../src/compiler/apart.puck). Values carried between iterations
can count, reduce integers or booleans with `+ - min max and or ^`, or
retain the last write. A reduction combines partial results, for
example by adding a subtotal from each core.

Allocate per-iteration scratch space inside the loop. With `return` or
`break`, stage writes in a stack buffer and copy the valid results after
the loop. Later iterations may already have executed by the time a core
detects the exit. Their writes must never become visible. Such a loop
can't carry additional counters or reductions.

**Size and scheduling.** [Splitting](../src/compiler/shares.puck)
requires a bound of at most 2²⁰ iterations and an estimated cost of at
least 15 µs on Zen 2 at that bound. The compiler chooses a grain size,
the target number of iterations in one range. Each range targets 5 µs
and at least 1/64 of the iterations.

For fewer than four ranges, only helpers already looking for work
participate. With none available, the caller runs the loop alone.
A longer loop wakes at most one helper for every two ranges. Overlap,
a busy or absent [helper team](../src/stub/team.puck), or
`sat(to - from) / 2 <= grain` keeps the loop on one core.

### A tick that fails

A [fault](abi.md#9-runtime-faults-in-world-code) or invalid input or `prev`
copy stops that world at its last completed tick. Other worlds continue.
Ports reading it return `none`. Questions wait.

The node uses [page digests](layout.md#9-the-state-hash) to identify
changed pages and back them up. After a fault it checks every live arena
and restores changed pages. `NOD31` reports either an unexpected write
to another world or damage to both a state and its backup. In the second
case, the damaged world must resume from its save at the next launch.
These checks can't detect writes outside the arenas or corruption that
never triggers a fault.

A failed first tick rolls back the switch. A fault in `migrate` refuses the
joint edit. An accepted edit retries stopped worlds from their last good tick.
Unchanged worlds wait for changed worlds to finish one tick.

The node saves all worlds and the failed tick's sealed input. A live editor
can retry. Player mode exits with `NOD32` if the displayed world stops.
Servers continue. A fixed-tick run continues while any world can tick.

## 5. Present fields

A present field tells the node to copy `length` bytes from arena offset
`from` to offset `to` in the present block. Both ranges must fit (`PLN08`).
The node uses this same list twice, before and after the tick, to
populate a [snapshot slot](layout.md#10-present-blocks-and-snapshot-tags).

## 6. Migration programs

A migration constructs state in a new arena while keeping the predecessor
read-only. This lets the node keep the old plan and state if migration
fails. Before execution, validate reads against the predecessor and
writes against the new arena (`PLN11`). Zero gaps and apply the new
defaults.

A program begins with a `u32` operation count, followed by that many
operations. Each operation begins with a [little-endian `u32`
opcode](../src/std/contracts/migrations.puck), then the payload below.
Offsets in the `from` arena refer to the predecessor. Offsets in the
`to` arena refer to the new state.

| Op | Payload | Effect |
|---|---|---|
| 1 `copy` | `u32 from, u32 to, u32 length` | copy old bytes to new arena |
| 2 `sext` / 3 `zext` | `u32 from, u32 to, u32 count, u8 from_size, u8 to_size, u16 0` | sign-/zero-extend `count` ints (`1,2,4,8,16` → wider `2,4,8,16,32`) |
| 4 `shrink` | `u32 old_pool, u32 old_capacity, u32 new_capacity, str path` | refuse switch if any slot `≥ new_capacity` is live |
| 5 `nullh` | `u32 new_block` | zero handles beyond their pool's new capacity |
| 7 `call` | `u32 new_block, u32 old_offset, u32 old_size` | call `migrate(old, new, env)`; return 1 refuses the switch, and the reason is logged |
| 8 `begin` | `u32 new_block, u32 ordinal` | call `ordinal` at start of this tick (§4) |
| 9 `unless` | `u32 from, u32 size, u64 number, u32 ops` | skip next `ops` ops unless `1,2,4,8`-byte value at `from` equals `number` |
| 10 `put` | `u32 to, u32 length, bytes` | write literal bytes to new arena |
| 11 `repeat` | `u32 count, u32 from_stride, u32 to_stride, u32 ops, u32 living` | repeat next `ops` ops `count` times (if `living != 0xFFFFFFFF`, live pool slots only; no nested `repeat`, no `unless` escaping) |
| 12 `hold` | `u32 to, u32 count, u8 size, u8 flags (1 signed, 2 int), u8 kind, u8 0, bytes[size] low, bytes[size] high, str path, str range` | clamp `count` values to `low..=high` |
| 13 `gone` | `u32 from, u32 count, u32 kept, str path, u32 length, bytes` | count discarded non-default elements (`kept = 0` for stopped scripts) |
| 14 `mend` | `u32 to, str path, str says, u32 length, bytes start, u32 length, bytes facts` | reset fields named by broken `facts` to `start` |

Opcode 6 is unused. Only `puckc run` emits `hold`, `gone` and `mend`.
`puck-channel release` rejects them. [Derived writes](layout.md#7-zero-initialization-and-derived-migrations)
and handle clearing precede `call`. A pending `migrate` runs only on a
layout change.

**Choosing a migration.** Recomposing an unchanged world preserves its
existing plan. For a replacement, the composer sets `before` to the full
digest of the predecessor plan. Equal arena digests allow a direct
copy. Otherwise the plan needs a migration from the old arena.

**Catching up across edits.** A sleeping world, save, boot schedule or
recording can span several edits. The worker starts at the target plan
and follows `before` backwards until it finds the newest plan that
accepts the current arena. It migrates a copy and repeats this search
until it reaches the target.

For example, suppose B accepts A and C accepts only B. A world saved
under A must migrate to B before it can migrate to C. B runs `begin`
for the instances it introduces because the next migration can read
those writes. It runs no ticks and answers no questions. C runs its
starts at the tick. A world that has never ticked begins only on the
final plan.

All steps form one switch. While waiting, ports read `none` and questions wait.
A failed step (`NOD34`), missing path (`PLN10`) or failed first tick preserves
the old save. The stopped world retries on the next edit. A repair must accept
the saved arena or one reachable from it. A running world continues on refusal.

**Special migration entries.** Blocks with `migrate` emit an empty
marker entry with
`from = SHA-256(tag("puck.migrated.v1") ‖ str block key ‖ UTF-8 migrate tokens)`.
Separate tokens with spaces. The zero-digest entry lists all `begin`
operations in block order. Omit it when empty. Predecessor programs
start only new instances.

See [arena reuse](abi.md#6-gates-and-retirement-epochs) for the lifetime
of the old state.

## 7. Composition errors

A truncated section gives `PLN01`, noncanonical bytes `PLN99` and an invalid code index or import cycle `PLN06`.
