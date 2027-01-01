# Plan

The composer writes immutable plans with
[Blueprints](../src/std/contracts/blueprints.puck), which reads them too.
The [node](../src/node/plans.puck) reads the same bytes. A switch takes effect at a tick boundary.

## 1. Products and their keys

An image, an interface, a layout and a shader are named by the SHA-256 of their bytes.
Builds finds what it made of a module by two keys. The first is the digest
of all that its code follows from, in this order: the compiler's own program, its system,
the numbers that a world gives it, with the text of the module if there are any, and what
the modules that it reaches and all interfaces mean. A module means its name and how it
stands in its program, its interface, its state layout, the one before it with its `migrate`,
what it draws, and the [text](../src/compiler/code_keys.puck) of its code. There a function goes by its
name only if others can ask for it. [Number inputs](lang.md#8-worlds) take their effective
values, so equal ones share code.

Where that key is new, each image and each shader is looked for by what its code means: the
digest of the compiler, the system and what its functions reach in the
checked modules. That is the digest of each function's [text](../src/compiler/code_keys.puck) and what
the names in it lead to, so the modules are put together only for an image or a shader that has to be
made. For an image the name of the module and the digests of the interfaces that it shows and calls go
before that. The key leaves out comments, places in the source, the names of private functions and of
values, and for an image the order of declarations. Which parameters are the members of one struct
stands in it, since a call hands these over together.

An image that has to be made takes what it can of single functions from a pack of its last build. The
[key of the machine code](../src/compiler/cache/cached_code.puck) of a function is of its steps behind the passes, and of
what code may ask of the functions, tables and system calls that these name. Making it sees no more than that of the rest
of the module. The pack also has the times that decide which loops run on several cores, each under all the code that the
turns of the loop reach. A trial of such a loop takes functions from the same pack.
A [linked program](../src/puckc/README.md#what-a-save-does-again) has such a pack too.

The digest of a body covers the module name, LF and the
printed [PIR](pir.md) including the function's push block, and what it calls. The module
name appears in fault messages.

Bodies travel into callers unless the module is raw, implements an interface, has a
cell or calls code whose body cannot travel. Those of a raw module that exports a function which
[leaves something open](lang.md#a-type-left-open) travel into raw modules.

[PUCKIFC v25](../src/compiler/interfaces.puck) writes the module name,
a flags byte, dependency-ordered types, inputs, exports, optional scripts, generics,
exported type indices, constants and optional number inputs with defaults.
Flags mark raw (1), implementation (2), raw contract (4), numbers (8), lane parameters
(16), asker parameters (32) and scripts (64). Implementations bind by interface hash.

A start value is the bits of one number: a byte that says which of its four words of 64 bits are not 0, and these words,
the lowest first. A member, a payload and a type say one for each number that a value takes in memory, so a number of
256 bits says four. A constant and a number input say each number whole. Facts and their terms are counted in 32 bits.

The exports are the functions that another image can call. One that runs only on a
card, takes a block or leaves something open is not among them: whoever calls it
makes it from its body. A module that implements an interface can export none
that runs only on a card.

Export order gives ordinals. Each entry carries the name, signature, parameter and
result types, effect, flags for positional arguments and for a result that may be left, names, shader restriction, facts, retained views and,
if it only returns a [formula](lang.md#a-number-that-a-type-takes) of whole numbers, that as a type.
A byte counts the views (255 means all). Each uses four bytes for `Of, Deep, Into, At`.
The rows about memory are part of the same bytes and the same key. For an
allocation, `from_in` names it within the function. Two views with the same
source and name may show the same memory. In a result, depth 1 names a view at
`into_in` and depth 2 a view there within what the view at `into_at` shows.
Flag 32 adds the asker index plus one, or zero for none. Generics record a type
parameter and entries per version. Flag 16 adds the lane parameter and counts.
A constant without a type stands there as two whole numbers in lowest terms, so `0.3` and
`0.3 + 0` give the same interface.

All forms of an image share import order, state layout, saves and replays.
[Instructions](../src/compiler/instructions.puck) says which level has which.
Identical images need only ISA 1 in the code table.

## 2. One world everywhere

A world is the same world on every machine. Its **plan** says what it is and has no machine code in it, so its bytes are
the same for each system and processor. What a compiler made of the plan for one processor stands in a **code table**, which
names the plan. A machine takes the plan and the one table that it can run.

| Name | What it is | Used by |
|---|---|---|
| plan digest | SHA-256 of all bytes of the plan | whoever has to load a plan: the manifest, a checkpoint, a switch in `TickInput`, `before`, the code table |
| rules | `SHA-256(tag("puck.rules.v1") ‖ u32 kind ‖ u32 os ‖ rules section)` | whoever asks whether two worlds are the same: the state hash ([`layout.md` §9](layout.md#9-the-state-hash)), the chain ([`input.md` §3](input.md#3-the-chain)) and a replay |
| present schema | `SHA-256(tag("puck.present.v1") ‖ present section)` | present slots ([`layout.md` §10](layout.md#10-present-blocks-and-snapshot-tags)), frame thread |
| arena digest | what lies where in the arena (§3) | migrations |
| digest of a code table | SHA-256 of all its bytes | `host.map`, the manifest, the code table after it |

[PlanDigests](../src/std/contracts/plandigests.puck) makes those in the middle for the compiler, the tools and the node.

### The rules

The rules are what a world does: its rate, its parts and where they lie, what it takes and gives, and the **source** of all
that runs in its ticks. Two worlds with the same rules, seed and inputs have the same state after each tick, so whoever
compares states, continues a chain or plays a replay asks for the rules and for nothing else. They do not depend on

- the system, the processor, its level, or how good the code for it is;
- the compiler. It is no part of them, and neither is anything that it found out: a range, a fact, a proof, a price. So a
  new compiler makes the same world of the same source;
- how the world came to be. An edit that is undone gives the rules that were there before. `before` and the migrations
  stand in another section of the plan, and what `migrate` says is no part of the rules;
- what the world shows, and what it may spend. These are other sections too.

If two compilers, or the code for two processors, do compute something else from one source, that is a fault of a compiler
and never a second world. The rules say that the worlds are the same, the state hash differs from the first tick that
differs, and [`puckc why --compare-path`](../src/puckc/README.md#asking-why) finds it.

[SourceDigests](../src/compiler/whole/sourcedigests.puck) makes the digest of the source: of the tokens as they are
written and of what each name in them stands for, and of nothing else that the reading finds. It begins with the state, `begin` and
`tick` of each instance and the functions that other worlds ask, and goes on to each declaration that these name, in
whichever module, the library too. With the `tick` of an instance count all [scripts](lang.md#scripts) of its module,
those of its structs too, which the `tick` goes on with and no name says. A script that nothing in the sources starts is
a part of the world all the same: the state holds how far it is, and a state from before can have it at a `wait`.

- A name alone leads to the declaration of its own module, `Module.name` to that of the other, and of an interface to
  each module of the world that implements it. Where two modules have one name, as one of the program and one of the
  library, it is the one that the program takes.
- `value.name(...)` leads to the function or the script of that name in the module that declares the type of the value.
  Only the reading knows that type, so it says which module. Where it does not, or where a body for several types leads
  to several, each module counts that declares a type which was met. No function that is called is left out: whoever
  composes a world holds that against the code of its roots, and makes no plan where one is missing.
- `hash` leads to `MulCrc.fold_word`, a population to all functions of `Populations`, and JSON to the `read_json` and
  `write_json` of the types and to all functions of `Json` and `JsonSupplies`, which the language calls.
- A constant counts with all that its code names, also in a `raw` module that
  [only the compiler runs](lang.md#what-makes-a-constant). An edit there makes another world, whether or not it changes
  the value.
- A constant from a [file](lang.md#data) counts with what the file has.

**What a name counts for.** A world does the same whatever its source calls the things that only the source can see. So
such a name counts as what it stands for: a variable by its number in the declaration that has it, and a declaration or a
module by its number in the order in which they are met. That order begins with the names that the world gives, and no
other name decides it. A new name for a variable, a parameter, a function, a constant, a type or a module leaves the world
as it is. The same letters that now stand for something else make another one: a parameter that gets the name of the
function that was handed on, or a call that goes to another module.

A name that somebody else can know counts by its letters too:

- what a state, a struct, an enum or a script has, and the types in a state, an input or a script: layouts and `migrate`
  find it by its name;
- the names of inputs, cells, scripts, passes and populations, and those in `was`;
- the functions that other worlds ask, their parameters and the types that they take and give, for a question has them;
- each `random` item, since [what it draws](arithmetic.md#4-random-draws) follows from its name;
- the words of the language, and any name of which nothing here says what it stands for.

A number counts by its value and the type that stands behind it, so `16` and `0x10` are one, as are `0.5` and `0.50`, but
`1` and `1.0` are not, nor `1` and `1u32`. A number without a type takes it from where it stands, and that is the same
wherever all other words are. A text in quotes is its value. Comments, spaces, line breaks, a comma before a closing
bracket, where a declaration stands and the file of each do not count, nor does `export` before one.

**The order of the declarations.** It counts only where it says what is done. [Scripts](lang.md#scripts) go on one after the
other, whether the state has them or a struct, and each pass draws over the ones before. So the digest has the order of
both. The rules have a place and no name for each input of an instance, and the key of each function or script that other
worlds ask for but not its name. So the digest has the names of both: the inputs by their places, which follow from their
names, and the functions by their keys. The members of a state, a struct or an enum have an order too, but that lies
within one declaration.

```
source = SHA-256(tag("puck.source.v6") ‖ u32 instances ‖ {module, text numbers, u32 n, word name*n}* ‖
                 u32 roots ‖ {u32 instance, word, u32}* ‖ {item, u32 module, u8 extent, words, end}* ‖ order ‖ end ‖
                 {u32 item, word}* ‖ end ‖ {u32 item, u32 variable, word}* ‖ end)
```

`numbers` are the [number inputs](lang.md#8-worlds) that the world gives, and the names behind them are those of the
inputs, of the number inputs and of what other worlds ask for. A root is one of the names above with the number that its
declaration got. `order` has the scripts and the passes of each module as they stand in it, by their numbers. The
declarations follow in the order in which they were met. Extent 1 is the head of a function alone, as an input asks for
it, and 2 is all of it. Behind them come the letters that count of declarations and of variables. Each part of `words`
begins with a byte:

| | What it is | What follows |
|---|---|---|
| 0, 1 | a declaration; the end of its words or of a list | its number; nothing |
| 2 | the start of a statement | nothing |
| 3, 4 | a sign such as `+`; a name by its letters | the size, then the bytes |
| 5, 6 | a text in quotes by its value; what a file has | the size, then the bytes |
| 7 | a whole number | 32 bytes, then its type as a name |
| 8 | a number with a point, without zeros that say nothing | the size, the digits, then its type as a name |
| 9, 10 | a variable; the place where it gets its name | its number in the declaration |
| 11 | a declaration | its number |
| 12 | the name of an argument | the place of that parameter |
| 13 | a module | its number |
| 14 | a type and its lanes in one word such as `TxN` | both, each as 4 or 9 |

What is still another world, though it does the same: statements in another order, `b + a` for `a + b`, or a function that
was put in the place of its call.

## 3. The plan's bytes

```
off      size  field
0        8     magic 50 55 43 4B 50 4C 4E 07 ("PUCKPLN", version 7; PLN02)
8        4     kind: 1 world plan, 2 node plan (PLN03)
12       4     os (platform): 0 for a world plan, 1 Windows, 2 Linux, 3 a page of the web or 4 UEFI for a node plan (PLN03)
16       4     rules section size R
20       4     history section size H
24       4     present section size P
28       4     budget section size B
32       R     rules section
32+R     H     history section
32+R+H   P     present section
32+R+H+P B     budget section; the plan ends here
```

Kind, OS, entry block and run ordinal must agree (`PLN03`). The composer
emits no seats, ports, exports, asks, answers or data for a node and writes
zeros for its present section. [Nobody checks](#8-what-compose-refuses) all those zeros.

A node is the program of one system by nature: it opens windows and devices. So its plan says the system, and there is one
for each. It has the same form, and its code lies in code tables too. Only worlds are one thing everywhere.

### The rules section, in order

```
str     family              world name, or 'node'
u32     rate                ticks per second, dividing 50,400 (PLN04)
u32     arena size          a positive multiple of 64 (spec/layout.md §6)
u32     entry block         node plans: module instance exporting 'run' and workers; world plans: 0xFFFFFFFF (PLN03)
u32     run ordinal         node plans: ordinal of 'run' in that image; world plans: 0xFFFFFFFF (PLN03)
D       source              the digest of the source (§2)
u32 n   blocks              block 0 '_world' at offset 0 (no tick), then module instances at 64-aligned offsets:
          str key, u16 w, str was[w], D layout, u32 offset, u32 size, u32 tick,
          u32 n, u32 input[n] (TickEnv.input offsets)
u32 n   schedule            each module instance block index once, in tick order (§5, PLN07)
u32 n   seats               {str key, D command layout, u32 offset in '_world', u32 places (0 for one record that is not
                             optional), D layout of the record of one place, u32 offset of the marks of its
                             players, u32 answer whose askers bring players here (or 0xFFFFFFFF),
                             u32 offset in that optional answer of what the function gives (PLN16)}, sorted by key
u32 n   ports               {str key, D record layout, u32 offset, u32 size, str source}, sorted by key
u32 n   exports             {str key, D record layout, u32 offset, u32 size}, sorted by key
u32 n   asks                {str key, D question layout, D answer layout, u32 offset, u32 places, u32 stride,
                             u32 question at, u32 answer at, u16 new (1 if each question starts a world),
                             u32 key at, u32 key size (zero for an unkeyed ask and required zero with new), str source},
                             sorted by key. Question and answer offsets start at the record, key at the question.
u32 n   answers             {str key, D question layout, D answer layout, u32 block, u16 askers,
                             u16 later (1 for a script, which answers when it returns), u32 offset,
                             u32 stride, u32 answer at}, sorted by key; one row of `stride` bytes for each asker (PLN16)
u32 n   data                {str key, u32 offset in '_world' of the 32 bytes of its digest}, sorted by key
u32     rest                quiet seconds before a keyed world can sleep (spec/input.md §5),
                             or 0 without a key
```

### The history section

```
D       before              the plan that this one was composed against, or zero (§7)
u32 n   carries             {u32 block, u32 ordinal}: the export of each instance with a `migrate`, sorted by block
u32 n   entries             {u32 ordinal}: the export that each of the answers is, in their order. Another function in
                             the module changes this number and not the world.
u32 n   migrations          {D from (predecessor arena digest), u32 n, ops[n] (§7)}, sorted by 'from'
```

Indices start at zero. `0xFFFFFFFF` marks an absent tick.
Sorted keys increase strictly. Keys compare by their UTF-8 bytes.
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
D       picture             what the passes say, or zero without any
```

`picture` is SHA-256 of the frame program that the passes would give with target 0 and, in the place of each shader, the
digest of its source, made as in §2 from the pass. So a change of a shader makes another plan, for each graphics card.

See [budget section](budget.md#2-the-plans-budget-section).

### The code table

A code table has what was made of one plan for one processor. Its digest is not in the plan.

```
0       8     magic 50 55 43 4B 43 4F 44 02 ("PUCKCOD", version 2; PLN02)
8       4     processor: 1 x86-64, 2 arm64, 3 web (WebAssembly)
12      4     zero
16      D     plan
48      D     before: the code table of the plan before for the same processor, or zero
80      u64   stack bytes: the deepest of its forms (spec/budget.md §2)
88      u32 n codes        n mapped bindings (spec/image.md §4; acyclic, PLN06):
                             u32 k, {u32 isa, D image}[k]          ISA 1, then ISA 2 where its code differs; both share one
                                                                   interface and the slots below
                             u32 m, {u32 target, u32 ordinal}[m]   per import: code index, 0xFFFFFFFF/0 cell, 0xFFFFFFFE/0
                                                                   platform, or 0xFFFFFFFD/0 split (CodeSlot.Split)
        u32 n code[n]      by block of the plan its code index, or 0xFFFFFFFF
        u32 n frames       {u32 target, D program}, sorted by target: 1 SPIR-V, 2 WGSL, 3 machine code
                                                                   ([frame.md §4](frame.md#4-the-frame-program))
```

The two levels of a processor stand in one table: the [ABI](abi.md#1-the-puck-abi) says what they are for x86-64, and
[web §4](web.md#4-modules) for a page. Another processor is another table and changes nothing that is there. A node refuses a
table that names another plan, another processor or another number of blocks (`PLN06`).

A [signed manifest](release.md#1-the-manifest) names the table of each of its plans. A machine finds that of an older plan by
`before`, from table to table, and takes [no other plan](release.md#which-plans-a-machine-takes). So each byte that runs is
named by a digest in an object whose digest was signed. The table says for which plan it is, so none can stand in for another.

## 4. Arena, blocks and what an instance sees

```
arena digest = SHA-256(tag("puck.arena.v1") ‖ u32 arena size ‖ u32 n ‖ (str key ‖ D layout ‖ u32 offset ‖ u32 size)*n)
```
Hash blocks in plan order. Inputs point into `_world` or an earlier scheduled
block (`PLN07`, `PLN08`). Seats, [ports and question rows](input.md#5-ports)
fit `_world`. Seat lengths fit `u16`. Exports fit the arena.

Ports and exports use layout `T`. Questions and answers use optional layouts. An optional of a `bool`, an enum or a
number with a range can be [one number without a tag](layout.md#2-sizes-and-alignment).
A wrapper for a non-struct uses the field `value`, or `places` for arrays.
`source` names `World.export`.

An input of [data](lang.md#data) points behind the surroundings of all instances, where the node keeps the address and
the length of the bytes with that digest, or two zeros without any.

Answer entries follow module exports. An `asker` function takes
`(ptr state, ptr question, ptr answer, u32 row)`. A script takes the same
arguments and returns `bool`. A non-null question starts it. A null question
collects the optional answer and returns the running flag.

## 5. One tick, in order

The [scheduler](../src/node/scheduler.puck) follows this order even on replay.
[Seal all due inputs](input.md#5-ports) before running any tick.

1. Switch to the prepared plan before sealing input. Migrate into a fresh arena
   unless the worker already did so. If `migrate` refuses, keep the running plan and arena,
   [report refusal](input.md#6-prepare-switch-and-report) and seal without switching.
   Co-edited worlds switch atomically. Until all have the edit or have refused it, no question starts a world.
2. If a present slot is free, copy the previous half. Then apply [sealed input](input.md#5-ports) to `_world`.
3. Run all due `begin` calls in schedule order, decide arrived questions, then run
   scheduled ticks with their due [scripts](lang.md#scripts).
4. Collect script answers, number new questions and extend the chain with the
   running plan and sealed input. The [state hash](layout.md#9-the-state-hash) can come later.
5. Publish [both halves](layout.md#10-present-blocks-and-snapshot-tags) if a slot
   was available. Blending across a switch requires equal present schemas.

### Functions inside of others

Small functions stand in the place of the calls of them, as the passes walk through each function behind those that it
calls. [Limits](../src/compiler/passes/polishing.puck) in steps decide which: on the size of what goes in everywhere and
of what goes into loops, on what all copies of a larger one add, and on what is left of one whose arguments are known in
part. A function that holds a secret stays as it is.

### Loops on several cores

Worlds can run concurrently. One thread runs each world's schedule.
A tick can split independent iterations across cores under
[PIR §3.9](pir.md#39-steps-on-several-cores) and [ABI §8](abi.md#8-a-loop-on-several-cores).

Independence allows reads of pre-loop
state or the iteration's own writes. Carried values may count, reduce integers
or booleans with `+ - min max and or ^`, or retain the last write.
Per-iteration scratch belongs inside the loop. With `return` or `break`,
stage writes in a stack buffer and copy after the loop so later iterations
cannot commit. This case excludes carried counters.

Splitting requires a bound of at
most 2²⁰ and an estimate of at least 15 µs on Zen 2 at that bound. The
[estimate](../src/compiler/passes/grains.puck) counts the steps that the passes leave of a turn, so it is
the same on every machine, and so is what is split. Each range
targets 5 µs and at least 1/64 of the iterations, so the number of ranges tells
the team what the loop takes. A loop of fewer than 4 wakes no helper: those that
still look out take ranges, and without any the caller runs the loop as if it was
not split. A longer loop wakes at most one helper for each two ranges.
Overlap, a busy or absent [helper team](../src/host/team.puck), or
`sat(to - from) / 2 <= grain` keeps the loop on one core.

### A tick that fails

A [fault](abi.md#9-a-fault-in-the-code-of-a-world) or invalid input
stops that world at its last completed tick. Other worlds continue.
Ports reading it return `none`. Questions wait.

The node backs up changed pages using [state digests](layout.md#9-the-state-hash).
Of an arena of 16 KiB or more it does so only after some ticks, up to 64, and
keeps their sealed inputs. After a fault it goes back to that state and runs
those ticks once more, and the [chain](input.md#3-the-chain) proves the inputs.
Only a tick that follows from its state and input alone waits like that: the
first tick, the first one on another plan, and each change of a state by anything
else than a tick are hashed at once. `puckc run --verify-replay` runs every few ticks once
more and stops a world that comes to another state (`NOD39`).
On a fault it checks every live arena and restores changed pages.
`NOD31` reports an unexpected write to another world or damage to both
the state and its backup. In the latter case the damaged world must
resume from its save at the next launch. Where the state is hashed late, that
write can be up to 64 ticks old, and so can a bit that the memory of the machine
flipped: running these ticks once more comes to another state, which replaces it.
This check misses writes outside the arenas, corruption that triggers no fault,
and what was already in the state when it was hashed last.

A failed first tick rolls back the switch. A fault in `migrate` refuses the
joint edit. An accepted edit retries stopped worlds from their last good tick.
Unchanged worlds wait for changed worlds to finish one tick.

The node saves all worlds and the failed tick's sealed input. A live editor
can retry. Player mode exits with `NOD32` if the displayed world stops.
Servers continue. A fixed-tick run continues while any world can tick.

## 6. Present fields

The compiler follows state members through indices and projections in ticks,
scripts and exported state operations. A store or a possible escape keeps
the member in both halves of each slot, even for a single later write. If
the compiler cannot identify the member, it keeps all possible targets there.
Initialization in `begin` and migration precede first publication. A field
proved fixed thereafter is uploaded from that generation's state once, after
publication and before its first draw. Both ticks then use those same words.
A replacement gets its own upload even when the schema matches.

Each positive `length` copies that many bytes from arena offset `from`.
Bit 31 of `to` selects the fixed block. The other bits give the byte offset
within that block or, with the bit clear, within each changing half of size
`P`. Both ranges must fit and destinations cannot overlap (`PLN08`). Fixed
destinations start on a word boundary. The last ends the block, rounded up
to a word. A pass with only fixed fields tags its base the same way.

Readers of the same arena field share its fixed copy. A mixed instance
starts each changing half with one address word per fixed field. An
instance showing only fixed fields reads them directly unless it needs
several fields including another instance's. In that case the addresses
also live in the fixed block and the pass starts there.

A row of length zero writes one such word at `to`. Both offsets are word
aligned and `from` names the field in the fixed block. This block begins
after the first two halves on the card, so the word holds
`(2 × roundUp(P, 8) + from) / 4`.

## 7. Migration programs

Before execution, check writes against the new arena and reads against
the read-only predecessor (`PLN11`). Zero gaps and apply the new defaults.
Each program starts with `u32 count`, then `count` operations. Each starts with a
[little-endian u32 opcode](../src/std/contracts/migrations.puck) followed by its payload.

| Op | Payload | Effect |
|---|---|---|
| 1 `copy` | `u32 from, u32 to, u32 length` | copy old bytes to new arena |
| 2 `sext` / 3 `zext` | `u32 from, u32 to, u32 count, u8 from_size, u8 to_size, u16 0` | sign-/zero-extend `count` ints (`1,2,4,8,16` → wider `2,4,8,16,32`) |
| 4 `shrink` | `u32 old_pool, u32 old_capacity, u32 new_capacity, str path` | refuse switch if any slot `≥ new_capacity` is live |
| 5 `nullh` | `u32 new_block` | zero handles beyond their pool's new capacity |
| 6 `some_or` | `u32 from, u32 to, u32 count, u8 from_size, u8 to_size, u8 flags (1 sign-extend, 2 held, 4 held signed), u8 0, bytes[32] old_none, bytes[32] new_none`, with 2 also `bytes[32] low, bytes[32] high, str path, str range` | for `count` numbers (`1,2,4,8,16,32` bytes, `to_size ≥ from_size`): where one is `old_none`, write `new_none`; else extend it, hold it in `low..=high` where asked, and write `to_size` bytes |
| 7 `call` | `u32 new_block, u32 old_offset, u32 old_size` | call `migrate(old, new, env)`; return 1 refuses the switch, and the reason is logged |
| 8 `begin` | `u32 new_block, u32 ordinal` | call `ordinal` at start of this tick (§5) |
| 9 `unless` | `u32 from, u32 size, u64 number, u32 ops` | skip next `ops` ops unless `1,2,4,8`-byte value at `from` equals `number` |
| 10 `put` | `u32 to, u32 length, bytes` | write literal bytes to new arena |
| 11 `repeat` | `u32 count, u32 from_stride, u32 to_stride, u32 ops, u32 living` | repeat next `ops` ops `count` times (if `living != 0xFFFFFFFF`, live pool slots only; no nested `repeat`, no `unless` escaping) |
| 12 `hold` | `u32 to, u32 count, u8 size, u8 flags (1 signed, 2 int), u8 kind, u8 0, bytes[size] low, bytes[size] high, str path, str range` | clamp `count` values to `low..=high` |
| 13 `gone` | `u32 from, u32 count, u32 kept, str path, u32 length, bytes` | count discarded non-default elements (`kept = 0` for stopped scripts) |
| 14 `mend` | `u32 to, str path, str says, u32 length, bytes start, u32 length, bytes facts` | reset fields named by broken `facts` to `start` |
| 15 `fewer` | `u32 from, u32 to, u32 length, u32 bits, str path` | copy the first `bits` bits of `length` old bytes, and count those behind them that are 1 |

Only `puckc run` emits `hold`, `gone`, `mend`, `fewer` and a `some_or` that holds (`puck-channel release` refuses them).
Unchanged recomposed worlds keep their existing plan.
[Derived writes](layout.md#7-zeroing-and-what-migrations-derive) and handle
clearing precede `call`. A pending `migrate` runs only on a layout change.

The composer sets `before` to the predecessor plan digest, and that of the code table to its code table. Equal arena digests
allow a direct copy. Otherwise the plan needs a migration from the old arena.

A sleeping world, save, boot schedule or replay can span several edits.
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

## 8. What compose refuses

A plan with too few bytes for the lengths that it says gives `PLN01`, and so does a section with too few for what it says
that it holds. One with bytes left over gives `PLN99`. An invalid code index or import cycle gives `PLN06`.

A plan can come from elsewhere, so whoever opens one checks it again:

- The [release tool](../src/channel/channel.puck) and the node open every plan with [Plans.open](../src/node/plans.puck),
  a node plan too: the one before it publishes a plan, the other before it prepares it, its own among them.
- The host reads of a plan [what it needs to map it](../src/host/plan.puck), and refuses that by itself, since it
  maps the plan of the node before there is a node.
