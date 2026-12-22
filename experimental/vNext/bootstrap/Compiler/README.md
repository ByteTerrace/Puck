# puckc

Separate complete programs with `--and`. Without paths, queries and refactorings cover
[these programs](Products/Ask.cs) and each world.
See [diagnostics](../../spec/lang.md#diagnostics) for applying fixes.

`puckc ask Chance` lists the module’s exports in file order with each
signature and the first sentence of its documentation. `puckc ask chance`
points to the module alongside matching names. `puckc explain T011` lists
examples by case. Use `puckc explain T011.stack` for the local buffer edit.

`puckc ask` of a constant that is a formula says what it is worth: `const in_page = page - 1`
is worth `4095`. A constant that is made of another stands for it under another name, so
`puckc ask page` lists, after the places that read `page`, the uses that reach it through
`in_page` and every other constant made of it.

`puckc ask Module.function --code` lists the machine code of a function of the standard
library, or of the program whose paths follow. Where an instruction holds a number that a
constant is worth which the function reads, by itself or in a function that it calls, the
line ends with the constant and its formula: `and rax, 4095` with `; in_page = page - 1`.
Only those constants are looked for, so a number that happens to equal some other constant
stays bare. So does a number that the compiler made of a constant: a division by
`stub_block = page` that became a shift holds 12, which no constant is. Two constants of
one function that are worth the same are both named, also beside a number that came from
elsewhere in it. The names are the listing's alone: the code is made from the numbers.

## The front end in Puck

`puckc` reads every source with code that is written in Puck.
[Words](../../src/compiler/words.puck) scans UTF-8 bytes,
[Grammar](../../src/compiler/grammar.puck) parses the tokens into a flat tree and
[Form](../../src/compiler/form.puck) formats it. [Front](../../src/compiler/front.puck)
is the way in: the caller hands over the text of a source and, once, the system's
functions for memory.

What is made of a source stays where it was made. [Files](../../src/compiler/files.puck)
opens an [arena](../../src/std/memory/arenas.puck) for each source, and in it lie the text, the
tokens, the tree, the mistakes with their words and the formatted text, each array as long
as it is. Their parts work in a second arena, which ends with the call. A node takes 13
bytes: one for its kind, and where the node after it and its first and last tokens are. The
nodes stand in the order of the text, each before its parts, so a part is found by its number
and the tree holds no lists of parts. What a later part finds out about nodes goes into an
array by the same numbers, in room from the same arena.

[Syntax.cs](Front/Syntax.cs) reads that memory in place. The object `Tree` owns it and gives
all of it back in one call when no C# object holds the tree any more. A session that replaces a
source cannot end it sooner, since kept products still point at the syntax of the old one.

The rest of the compiler is C# and cannot compile those modules before it can read
them. So `puckc` is built with a seed, [`front.code`](../seed/front.code):
the machine code of those modules as the compiler before made it, for Linux and Windows in
one file. [Front.cs](Front/Front.cs) maps it at the first use. Its
[README](../seed/README.md) says how it is renewed, and how to get out of a bad one.

The search for cycles of calls is one of those modules
([Cycles](../../src/compiler/cycles.puck)), and the verifier of PIR and the linker ask
it through `Recursion.Search`, which the compiler sets when it is loaded. It works in an
arena that it opens and closes itself.

[LayoutWriter](../../src/compiler/layout_writer.puck), another of them, writes the descriptor
of a layout, by the sizes in [Measures](../../src/std/measures.puck) that the node opens it with.
It also refuses what no layout has, and checks a descriptor by writing it again.
[Layout.cs](../Formats/Layout.cs) asks it through `LayoutDescriptor.Writer` and
`LayoutDescriptor.Checker`, asks the same sizes for the types of the compiler through
`Measure.Rules`, and makes the types that a checked descriptor says. The seed holds all that `front.puck` exports, so the compiler before makes the
seed that a new name in `Front.Called` needs: run `puckc seed`, then build.

So are the parts that know machine code. One table in
[Instructions](../../src/compiler/instructions.puck) says what each instruction of x86-64 is
that the compiler uses: its name, operands, code and forms, and the registers that it writes. The
reader in the same module, the [Listing](../../src/compiler/listing.puck) for `puckc ask --code`
and the [Assembler](../../src/compiler/assembler.puck) work from it, so a new instruction is
one line. The emitter in C# notes the instructions of a function by name
([Assembler.cs](X64/Assembler.cs)) and hands all notes over at once. The assembler leaves out
what a register holds already, gives jumps their lengths and aligns loops.
[Held](../../src/compiler/held.puck) counts the numbers that code holds.

The files of programs are made there too ([Executables](../../src/compiler/executables.puck),
[Elf](../../src/compiler/elf.puck), [Pe](../../src/compiler/pe.puck) and
[Resources](../../src/compiler/resources.puck), as [specified](../../spec/executables.md)).
[Front.Executables.cs](Front/Front.Executables.cs) hands a linked program over and copies
the file out of the arena before it closes it. Making the seed's machine code writes no
such file, so this part needs no answers from before.

[Pir](../../src/compiler/pir.puck) holds PIR as tables: functions, regions, steps and
values, each a row, and a span of rows where one holds others. The numbers inside a
function count from its own first row. [PirText](../../src/compiler/pir_text.puck) fills
the tables from the text form and writes them back as [Printer](../Pir/Text.cs) does.
The text has no source marks and no measurements of workloads, so neither do the tables.

[Shaders](../../src/compiler/shaders.puck) turns a stage in that form into SPIR-V.
It lays every call in place and takes the steps in the order of the text, without
calling itself, as a graph of blocks and values
([ShaderCode](../../src/compiler/shader_code.puck)).
[ShaderWords](../../src/compiler/shader_words.puck) writes the graph as words, and
[ShaderRules](../../src/compiler/shader_rules.puck) reads those words again and holds
them to the [rules of target 1](../../spec/frame.md#2-the-gpu-subset). `Front.Shader`
hands over the text of the module, which the C# verifier has passed. Making the seed's
machine code writes no shader.

After a change under `src/compiler`, run `puckc seed` and build again. The old seed
reads the new sources, so a new word of the language takes two steps: accept both
spellings and renew the seed, then write the sources with the new one.
[`compiler/same`](../Laws/CompilerLaws.cs) fails while the seed is not what the
sources give. It also holds that the tree gives the text back, that every mistake
has words and lies in the text, and that formatting a file of this tree, or any
formatted text a second time, changes nothing.

A mistake comes from Puck as a code, a span, the number of its message and two
numbers for it (`Words.Diag`). Its words and edits stand in
[told_words.puck](../../src/compiler/told_words.puck) and [told_grammar.puck](../../src/compiler/told_grammar.puck),
which write them into [Said](../../src/compiler/said.puck).

## What a program uses

`puckc uses` ranks every function, constant and table by how often all its uses
together run in a tick, and names the places where most of that happens. Written
often is not run often: a name with 40 uses can run less than one with a single use
in a loop. `functions`, `constants` or `tables` narrows the list, paths replace the
checkout's programs, and `--most n` sets how many rows it shows. A row is one name:
two constants of the same value are two rows, because they mean two things. The last
line names what only tests use. `puckc ask <name>` shows the row of one thing beside
the lines that use it, once `puckc uses` has counted these sources.

The runs are counted and not guessed, for two jobs that cannot be added, so each has
its own list. In the first every world plays 120 ticks in the interpreter, alone,
from its beginning and without input, and the runs of all worlds are added. Over 600
ticks, 49 of the first 50 rows are the same. What the node calls of the library comes
from the [call records](../../spec/budget.md) of the same worlds. In the second the
compiler's modules in Puck read and format each file of the library once.

A place runs as often as its statement, in the code as it is written: a number that
the compiler takes out of a loop still counts for each turn, and what stands behind
an `and` or in a later arm of an `else if` counts as often as the first condition.
Nobody counts shaders, what a frame works out, the node's and the launcher's own
code, or the compiler's other jobs: the column `uncounted` holds how many uses of a
row stand there, and a dash stands where all of them do.

`puckc uses numbers` ranks the whole numbers as sources write them, so that `64`,
`0x40` and `1 << 6` are one number written three ways. Two numbers joined by one of
`<< >> * + - | &` count as the number that they give. Numbers with a fraction and
files with a mistake are left out and counted. The column `made` is how often the
code holds the number after the passes. A second list names the numbers that more
than one constant stands for: one thing defined twice, which wants one definition and
[other names made of it](#puckc), or two things that happen to be equal.

Below that stands what the machine code does with the numbers of each shape: 0, 1,
another single bit, every bit below one, and the rest. It counts each number that an
instruction holds, by the 8, 32 or 64 bits that hold it; the forms that hold none,
such as `xor r, r` for 0, `test r, r`, a scale in `lea`, `movzx` and `bzhi`; and the
places where a form is longer than its number needs, such as a `movabs` of ten bytes
for a number that fits 32 bits, each with a function to look at with
`puckc ask Module.function --code`. It follows no constant to the instruction that
carries it, and it changes no code. `--upper` counts the code for the upper target.

[Uses](../../src/compiler/uses.puck) gathers the numbers and ranks every list, and
[Held](../../src/compiler/held.puck) reads what instructions hold. Both run through
the seed as the front end does.

`puckc uses pieces` ranks small pieces of the [intermediate code](#puckc) by the cycles
that all places of one take in a tick: which computation the code does most, whatever
its functions and variables are called. A piece is two to six operations with one
result, whose values in between nothing else uses. Two places are the same piece when
their operations and types agree. Operands have no names, and a constant is only its
kind: 0, 1, -1, another single bit, a mask of low bits, or any other. The code is what
the machine-code selector gets, after inlining and the passes. What the selector makes
one instruction of counts as one operation: a shuffle with its lane reads, and
`low(a) * low(b)`, the product of the low halves of two lanes.

A piece can lie in another, so the table gives each operation to one piece: first to
the one that takes the most cycles, then to the one that takes most of the rest. The
cycles of its rows can be added. Runs are counted, from the same plays and call records
as above. Cycles are not measured: the price model times each piece alone, from its
operands to its result, on Zen 2 and Zen 4, and code around a piece runs at the same
time. The table leaves out the compiler's own code, and pieces with more than one
result.

## What a function is like

`puckc facts` prints one row for each function: what it costs in a tick and in a
call, its bytes, operations, registers, stack, spills, calls, jumps, the checks that
nothing proved and its dear instructions. A condition narrows the rows, and `--by`
ranks them by another column:

```text
puckc facts "leaf and spills > 0"
puckc facts "Sweeps and (checks > 0 or dear > 5)" --by bytes src/std
```

A word alone means more than 0, and a name such as `Lists` or `Lists.push` narrows to
a module or a function with its versions. An unknown word lists the columns. When the
question names `checks` or `dear`, the source lines of these stand below each row.
`--upper` tells of the code for the upper target.

A function that stands in the image of its module is told as it stands there. One that
every caller has the body of, and a version that a caller made for its types, are told
as they would stand alone: `in its callers`. A time holds that of what the function
calls, so rows cannot be added. It is the [price model](../../spec/budget.md)'s, with
the branches and turns of the [plays](#what-a-program-uses) where one ran the function.
A `~` says that a loop has no known number of turns and 100 are taken. For a function
that comes to more than 4 KB of code or more than 6 loops the time only says which is
dear: `Moths.tick` shows 300 µs where [prices.txt](../../spec/prices.txt) has 68 µs for
its whole world. `puckc ask` and `puckc prices` give the time of such a function.

What was found is kept with the build by the text of the program, and each time by the
code that it is of, so that a second question works out only what has changed.

## Playing worlds

For [live edits and headless play](../../spec/author.md#change-speed-during-a-crossing),
give worlds sharing a name separate `--out` directories. The worlds of one run
start at the same instant, keep one store and take an edit [together or not at
all](../../spec/lang.md#ports). The
window shows the first of them by name. Resume composes
against the checkpoint’s plan even if a newer edit was published.

An edit migrates from the plans that the node [says it runs](Products/Runs.cs). After a refusal
that is still the plan before, so nothing that the refused edit added needs to be retired. The
composer waits up to 5 seconds for the node’s answer to the last edit.

`--headless` plays at the same pace and takes edits without a window. End it with
Ctrl+C: it saves, checks the saves and prints the state. It exits with 1 if a world
does not run the last edit. `--ticks n` instead computes n ticks as fast as it can and
takes no edits. It exits with 1 if a world stopped.

## Asking why

Run `puckc why worlds/nightshift Keeper.heat --tick 2 --seed 1234` to see the last
assignment, its conditions and the values they used. The tick is absolute, starting
at 1. An assignment counts even when it writes the same value. An unexecuted
assignment does not count. Use `--deeper` for more of the chain.

- If a world [stopped](../../spec/plan.md#a-tick-that-fails), leave out the field and the tick: `puckc why <path>` names the tick that failed, its source line and the values there.
  Give the sources as they were. With `--recording` it explains the failed tick at the end of the recording. `puckc run` [says the same](Products/Why.Stop.cs) when it happens.
- Ask about a scalar, a vector or one lane, a record, or a member of an array element
  such as `Eclipse.totals[0].scoops`. A missing optional record gives `none` for
  its members. When one statement in a loop writes the same place repeatedly, the answer
  gives the count and shows the last write, with the loop variables of its turn, as in
  `y = 8, x = 4`. Turns of a loop without a variable count from zero. A turn that wrote
  nothing is left out. Causes that an earlier part of the answer gave are `(shown above)`.
- For a population ask for `Meadow.flock.count` or `Meadow.flock[3].at`. A number
  selects the current occupant of a place. Use `Meadow.flock[3:1].at` to follow
  generation 1 of place 3, or `Grove.flock[id].at` if `id` is a saved `flock.Id`
  in that instance. A removed ID gives `none`, even after its place is taken again.
- Ask about a script, its `running` flag or its time `left`, including on an array
  element such as `Lifts.cars[1].ride.left`. The answer names the wait and its
  deadline or shows the condition tested at that tick. A write after a wait
  leads back to the tick when the script reached it.
- A function's declared `where` facts appear with the member or lane values at
  the call, including in functions with `where T in any`. An `else` can check
  the relation during play. The answer shows the tests that ran.
- Compute results live for a frame. Asking about a pass names its kernel
  location and the local state fields it samples. Ask about those fields to
  follow their writes at a tick.
- Give `--against` a second seed or a directory of edited sources. Comparison
  begins at the initial state and stops at the first tick when the selected values
  differ, even if they agree again later. Prefix a directory named in hex with `./`.
  For edited sources the compiler also looks for an executed line in the chain that
  is missing from the other version. It searches up to 16 ticks on that path, or
  64 with `--deeper`. A comparison from the start needs a seed or recorded inputs
  if there is a save.
- Use `--seed` to start fresh. Without it the command reads the last local save under
  `--out` (default `out`), or starts with seed `0` if there is none. It leaves the
  save alone. A value already present in a save can only be traced back to the save.
  Replaying an edit across a migration needs the old sources and the switch tick.
- `--recording file` plays [recorded inputs](../../spec/input.md) with their own
  identity. Otherwise seats are vacant and other worlds send nothing. Use `--world`
  to select a world if several share the directory. For a reply you see the other
  world's export, the question tick and the local delivery tick. The recording
  does not contain the tick of the remote decision.

## Changing several files

Include the `rename` command in the commit
so a merger can rerun it first. It preserves [saved names](../../spec/layout.md#5-field-identity-and-lineage).

`change` can write bodies that still need repair. Review conversions from
addresses to views. `move` writes only after checking. Neither compares machine code.

## Building

OS import aliases are module-local. Identical [imports](../../spec/executables.md)
share a slot.

`compose` and `serve` start from plans in `<dir>/w` and layouts in `<dir>/o`.
Keep the previous snapshot through refusals and restarts, including a
momentarily empty file during a save.

`serve` and `run` publish the first build at once and then
[build it again from nothing](Products/Serve.cs) at low priority, for the first
edits. No save waits for examples, `property` blocks or [prices](../../spec/budget.md#1-what-a-world-declares).

## What the next process finds

`check`, `build`, `compose`, `serve` and `run` share a disposable
[cache](Products/Shelf.cs) in `out/kept`. Reuse requires the same
loaded assembly IDs, .NET version and [dependencies](../../spec/plan.md#1-products-and-their-keys).
`ask`, refactorings and laws bypass the cache.

Name entries by `SHA-256(tag("puck.kept.v1") ‖ D running ‖ D key ‖ str kind)`
using the [running compiler identity](Products/Identity.cs). Prefix the
payload with `SHA-256(str filename ‖ payload)`. Rebuild missing or damaged
entries silently. Above 256 MiB, evict the oldest entries down to 128 MiB.

This cache starts empty with each build of the compiler.
`puckc ahead` compiles what a first `run` needs before its world: the launcher, and the
node with and without a window. It keeps them, with the standard library, in `ahead/<running compiler identity>`
[beside the compiler's binaries](Products/Players.cs) and deletes what other builds left there. Every command
looks there after `out/kept`, and never writes there. `dotnet build vNext.slnx`
[runs it](../../Directory.Solution.targets); a build of one project does not, and the first run then
compiles the standard library once for the node and the launcher.

`check`, `build`, `compose`, `link`, `ask`, `reference` and the refactorings leave
[a process](Products/Standby.cs) behind, one for each checkout and build of the compiler.
It answers the next of these commands as a process of its own would, but .NET has already
compiled the compiler there, and like a session it keeps the [pieces](../../spec/plan.md#pieces-of-a-function)
of single functions. It takes one command at a time; a command that finds it at work
does its own work. It ends after 5 minutes without a command, and within seconds after the
compiler is built again or the checkout is deleted. It runs from a copy of the compiler in
the user's local application data, so it holds no file of the checkout. Set `PUCK_ALONE=1`
for commands that neither ask it nor leave one, as when you time a command.

## Native code

Keep startup and thunks safe before the [CPU check](../../spec/abi.md#1-the-puck-abi).
Windows thunk saves at displacements of 1 MiB or more need `UWOP_SAVE_XMM128_FAR`.
Reserve xmm0 for SHA steps. In functions using ymm registers use VEX encodings
and clear upper halves at call boundaries.

A vector constant other than zero, a `pshufb` mask among them, is read
from read-only data: one copy per link, named by its type and lanes and
aligned to its size. A scope reads it once; inside a loop it is read
once before the outermost loop.

A whole number that an instruction cannot hold is loaded into a register,
and not a second time while the register still holds it. Between two
labels the assembler knows what each general register was loaded with; it
forgets a register at any instruction that may write it and every register
at a call. A number of ten bytes that another register holds is copied in
three. After a label nothing is known, so a way that joins loads again.

Inline only imported [bodies that travel](../../spec/plan.md#1-products-and-their-keys).
Plans can rebind other imports. Preserve entry frames and unwind data.
Charge the code that runs.
Keep stack buffers in the frame whose return ends their lifetime.

Include the rounding bias when sizing [fixed formulas](../../spec/arithmetic.md#fixed-formulas).
Even when only a wrapped word survives, lower bits can break a midpoint tie.

Exceeding an iteration limit can fault after the last `ret`. Decode `0F B9 05`
plus a RIP-relative displacement to find `Module.function loop n`.
Line numbers would make comments change products.

The source limit is 1,048,576 UTF-16 units. A compile reports at most
200 diagnostics across all modules. The managed heap limit is 512 MiB.

## Reviewing native passes

- **Control flow.** Identify branches by position because PIR records
  compare structurally. Hoist work across a guard only if its proofs
  still hold. Before selecting a shared continuation for the second
  branch, clear the first branch’s deferred values and addresses.
  A path goes past the tests it [answers](X64/Shortcuts.cs), but never
  past a loop’s head: a loop entered further in would have two.
- **Comparisons.** Reverse the branch on the original result. Opposite
  ordered relations are both false for NaN.
- **Constants.** Restrict [constant folding](Lower/WorkedOut.cs) to
  simulation calls. Node code can query the processor.
- **Several cores.** [Split](Lower/Split.cs) runs before inlining, so the
  function of a range is inlined, priced and kept like any other. A pass that
  follows it may not assume that a `stack` buffer is untouched by a call that
  does not get its address: the context hands addresses on.
- **Addresses.** Fold narrower arithmetic into a 64-bit address only
  when it cannot wrap. Views may overlap. Preserve [load order](X64/Joins.cs)
  and the width of each read, but for the vector lanes that
  [Lanes](Lower/Lanes.cs) reads or writes as one access
  ([PIR §3.4](../../spec/pir.md#34-words-that-threads-share)). Read no byte
  the program does not. Only `lookup` proves a read stays in an
  immutable table.
- **Allocation.** A result can reuse a dying operand’s register. Check
  every operand and address still to be read before overwriting it.
  Include implicit writes to `rdx`. Check displacements after adding the
  frame offset and for each word of a multiword operand.
- **Flags.** A parallel move that zeros a register with `xor` can destroy
  a pending comparison or carry. Preserve both across moves.

## Laws

[`front/examples`](../../README.md#build-and-laws) does for the engine's sources what `puckc check` does for [any other](../../spec/lang.md#documentation).
Each block gets ten million PIR instructions, terminators included. Native execution charges a region on entry.
