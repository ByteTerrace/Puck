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

[Each function's record](../bootstrap/Compiler/Products/Relied.cs) lists what its code takes from other functions,
sorted by question. `Module.name` answers with a callee's **sentence**: an imported declaration's interface entry, or
a local one in the same encoding (types with ranges, facts, effect). `Module.name()` answers with an imported
body as in step 4. After the dependencies above, the build key appends one pair per function, tick, `begin`, `migrate`,
entry and shader stage, in that order:

```
relied name = SHA-256(tag("puck.relied.v1") ‖ compiler_id ‖ u32 n ‖ (str question ‖ D answer)*n)
```

Code calling a function whose sentence, or for an import whose body, the record lacks is refused (`PIR14`).
Functions the compiler makes answer to the record of the function they come from. `property` sentences are sampled
and are no question: nothing takes a fact from them. [`build/relied`](../bootstrap/Laws/ReliedLaws.cs) weakens a
sentence and keeps the callee's bytes, edits a `property` sentence and edits a body, and requires exactly the keys of
the relying images to move.

How one function's facts reach another's code, and what keys them:

| Path | Keyed by |
|---|---|
| Same-module callees: sentences, [compile-time runs](../bootstrap/Compiler/Front/Checker.Calls.cs), [folded calls](../bootstrap/Compiler/Lower/WorkedOut.cs), [inlining](../bootstrap/Compiler/Lower/Inliner.cs) | `source_hash` and the records |
| Imported declarations: ranges, facts, effects | [checker queries](../bootstrap/Compiler/Front/Doors.cs) and the records |
| Imported constants, tables and types | checker queries, once per image: the records hold no constant |
| Imported bodies copied, folded or run while checking | `Module.name()` (function hashes include callees) and the records |
| [`prove` facts](pir.md#33-proved-facts) in the caller's PIR | the function hash of that PIR, in the [machine key](../bootstrap/Compiler/Products/Build.cs) |
| Number inputs | `given` |
| Compiler and checker | `compiler_id`; [kept products](../bootstrap/Compiler/Products/Shelf.cs) also name the running compiler |
| `property`, `example`, `workload`, comments | none: checked or priced apart, never in an image |
| A [recording build](../bootstrap/Compiler/Products/CallRecords.cs)'s kept calls | none: that build keeps no products |

### Pieces of a function

A [session](../bootstrap/Compiler/Products/Session.cs) keeps [three pieces](../bootstrap/Compiler/Products/Pieces.cs) of each
function between builds, each under a key over everything its pass reads. An edit therefore checks and makes again only
the functions that it can reach. Passes and `migrate` are checked at every build of their module. Declarations, layout,
linking and the image remain work on the whole module. No key holds a source position. A kept piece moves with its text.

| Piece | Key |
|---|---|
| [checked body](../bootstrap/Compiler/Front/Checker.Kept.cs), with the PIR lowered from it | where the body stands, its text, and what each name written in it means in the module: a function's signature without its effect, a constant's value, a type with all it holds, or nothing. The answers that the check got from other modules are asked again. `begin` and `tick` add the state, the inputs and the random sources |
| PIR after inlining | the module name and the function's own PIR. A kept piece is taken only if its decisions come out the same when replayed: each callee made has the same digest, and is called as often and stays emitted as before. The inliner then counts the calls it replaced as a fresh run would |
| machine code for both targets | the platform's calling convention, the function's PIR after inlining, and of each name in it: an external's declaration, a table's element and values, a cell, or a function's inbound convention and effect. Kept code takes the statement marks of the new PIR |

A body is a function, one version of a generic function, `begin`, `tick`, or an `example`, `property` or `workload` block. A
declaration reaches a body only by its name, so an edit of a function's body checks that function alone, and an edit of
its signature also checks each body that names it. Three rules keep every message true:

- A body with a message is not kept, so each message is found again at every build, at its present place.
- A body that ran a function to work out a constant is not kept, because its result depends on that function's body.
- Effects, recursion and what an example may run follow from the bodies of callees. They are worked out after all bodies.

What is said of a file's comments stands while the file and what its imports offer do. What a function's own PIR says, and an
imported module as it is linked, are worked out once for each object, which never changes.

`serve` and `run` publish the first build before anything else, from the products that an earlier process kept. Then a second
session builds the same sources from nothing at low priority, and the next edit takes over its products and pieces.

The [process](../bootstrap/Compiler/Products/Standby.cs) that a command leaves behind checks the same paths from nothing before
it answers, and keeps the pieces from one command to the next. Each command has a session of its own there.

Modules are checked and lowered in the order of their imports. The machine code, image and shaders of each are made
[beside](../bootstrap/Compiler/Products/Build.cs) the checks of those that follow, which read none of them, and the functions of a module side by side.

**Both targets.** Every build, a save's too, makes each module for ISA 1 and for ISA 2 ([targets](abi.md#1-the-puck-abi)).
Checking, lowering and inlining are done once. The passes over a function's PIR then [ask the target](../bootstrap/Compiler/X64/Tier.cs)
where it matters: whether `pdep` and `pext` pay, whether one instruction does [three inputs of vector logic](pir.md#35-integers-of-128-bits-and-longer-ones), and how many bytes a vector may have. A function that did not ask is made once and serves both. One that asked is made for both side by side.
Where the two images have the same bytes, the plan lists only the one for ISA 1. So a plan, its hash and every hash made from it say
nothing about the machine that composed it, and a save goes on at any machine. The [launcher chooses](abi.md#1-the-puck-abi) for each
processor, and nothing in state, input or a recording says what it chose. Reference data for prices and call records is that of ISA 1.

| Law | What it holds |
|---|---|
| [`x86/ends`](../bootstrap/Laws/EndLaws.cs) | Both codes of a function give what the interpreter gives. The pair made for each module of std, the node and the worlds is what a build for each target alone makes. Plants: a mask that loses its top bit at ISA 2, and a pass that asks and does not say so |
| [`stub/ends`](../bootstrap/Laws/EndLaws.cs) | The launcher's choice for [ten processors](vectors/cpuid.txt), and for each with one bit less. The bytes that it maps, held to ISA 1 too. Plants: three bits or states that it forgets |
| [`node/ends`](../bootstrap/Laws/NodeEndLaws.cs) | What was recorded at one instruction set replays at the other to the same checkpoint, and a save made at one goes on at the other. Plant: an image for ISA 2 that is wrong in one bit |

A module's checked bodies are dropped once its last 8 builds did not take them. A session keeps at most 32,768 of each
other piece, then drops that kind.

| Law | What it holds |
|---|---|
| [`build/one-function`](../bootstrap/Laws/PiecesLaws.cs) | After each of a row of edits in one session, every message, key and image is what a build from nothing gives that generates code in order. The session begins with the pieces of another one. Five plants must each fail it: inlining replayed without call counts, an emission key without table values, the key of a checked body without what its names mean, a function looked at only once for calls that fold, and comments kept whatever the imports offer |
| [`front/one-declaration`](../bootstrap/Laws/PiecesLaws.cs) | With each body of std and the worlds touched, each declaration removed and each declared number raised in turn, the check says and makes what a check from nothing does |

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

One thread runs the schedule. Within a `tick`, a loop whose steps are free of each other runs in ranges on several cores
([PIR §3.9](pir.md#39-steps-on-several-cores), [ABI §8](abi.md#8-a-loop-on-several-cores)). An author writes nothing for it. The state after the tick is the same
bit for bit, whatever the number of cores.

- **Free** means that a step reads what was there before the loop or what it wrote itself, and never what another step wrote. A value that goes from step to step
  may only count, or gather whole numbers or `bool`s with `+`, `-`, `min`, `max`, `and`, `or` or `^`, or belong to the last step
  ([Apart](../bootstrap/Compiler/Lower/Apart.cs)). A `stack` buffer that every step uses anew has to stand inside the loop.
- A loop with `return` or `break` runs so if nothing reads afterwards what the steps after that one may have written: they write into a
  `stack` buffer, which is copied after the loop. Steps after that one have run too, so the loop may not count beside its own number: `at += 1` in a
  `for step in 0..n` can be proved to stay in a buffer only because an earlier step left. Work `at` out from `step`.
- **Long enough** means 40 µs or more on one core of the Steam Deck, at the usual price, for the most steps that the loop allows, and a limit of at most 2^20 steps
  ([Splitting](../bootstrap/Compiler/Products/Splitting.cs)). A range is about 5 µs of that, and at least a 64th of the steps. A loop that turns out to have no more than two ranges, or whose
  buffers overlap after all, runs as written.
- A plan is admitted by what its tick takes on one core. `puckc prices` prints a world with such loops on four cores too.

`puckc ask Module.function` says of each loop of a tick that may be long enough how many steps a core takes at a time, or the line that keeps
the loop on one core and why. `puckc run --ticks n --cores k` runs `n` ticks on at most `k` cores and says how long they took.

### A tick that fails

A tick fails if a [fault](abi.md#9-a-fault-in-the-code-of-a-world) ends the code of the world, or if its sealed input or its `prev` copies do not fit
the plan. The world then stops after its last completed tick. The other worlds of the node complete the tick and go on.
[Their ports](input.md#5-ports) that read the stopped world hold nothing from the next instant on, and their questions to it wait.

- **The state** after each tick is kept beside the arena, with the digest of each page. The [state hash](layout.md#9-the-state-hash) computes these digests anyway, and
  only pages whose digest has changed are copied. With the protected call this costs 0.05 µs a tick for a world of 4 KiB, 0.2 µs for one of 256 KiB
  that writes four pages, and 2.9 µs if it writes all 64 (Ryzen 7 7800X3D). After a fault, the pages of the arena that differ from their digest are copied back.
- **Nobody reads the state in between.** All worlds of an instant seal their input before any of them ticks, saves copy the arenas between two
  instants, and a frame reads only what a completed tick published. Chain, state hash and tick number change after the code of the tick has run.
- **Other worlds.** A fault can follow from a proof that does not hold. The code may then have written to the state of another world. After each
  fault the node therefore checks and restores the arena of every world, once all worlds of the instant have ended their ticks. It logs `NOD31` for each
  one that had changed. A write to memory outside of the arenas, one without a fault, or one to a world that ticked at the same time, is not noticed.

**Going on.** Every edit that the node takes lets the stopped worlds try the failed tick again, because the cause may lie in another world. A world
whose plan changed tries at the next instant, migrated from its last completed tick. A world with the same plan tries once all worlds with a new plan
have completed a tick on it. The other worlds find it again after its first completed tick. Without an edit a world tries again when the node starts anew.

**The first tick on a new plan.** If it fails, the world goes back to the plan and the state that it had before the switch, and stops there. The new
plan is refused. The next edit migrates from that state, so the `begin` of a module that the refused plan added has not been lost.

**`migrate`** runs in a protected call too. A fault in it refuses the edit for all of its worlds, and every world goes on with its old plan.

**What the node does meanwhile** is decided in one place, `ends_by_itself` in the [scheduler](../src/node/scheduler.puck):

| Who runs the worlds | After a world has stopped |
|---|---|
| an author, with `puckc run` | the node waits for the next edit, even if no world ticks |
| a player, if the world in the window has stopped | the node saves every world and ends with a [message](release.md#what-the-player-is-told-and-the-log) (`NOD32`) |
| a server, or a player if another world has stopped | the other worlds go on |
| a run of a fixed number of ticks | it goes on while any world ticks |

At the instant of a stop the node [saves](release.md#installed-worlds-and-replays) every world. The worker thread then stores the sealed input of the
failed tick with the saves, and logs its name with the cause.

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

A truncated plan gives `PLN01` and noncanonical bytes give `PLN99`. An invalid code index or cycle gives `PLN06`.

## Example of a build key

For module `shape`, hashing the text `module shape` with one trailing LF gives
`source_hash = 24c6b1e7df1643390664247059f494f0921b6c4baab524f5f2b4c8cb415fef42`.
Omitting that LF gives `f25d659084634b76967f0001ebec680081ab827bb59e51525e979719421219f8`.

Use the first hash, `SHA-256(ASCII "a compiler")` for `compiler_id`, target `x86-64-v3+spirv-1.6`,
empty options and no imports. The build key is `5938c1d554dd2bf2c4d81722c96402d1ece4cb5f8e80515ff1eb6f741f32d4c4`.
