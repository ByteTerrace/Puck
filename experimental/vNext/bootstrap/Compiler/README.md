# puckc

See [language rules](../../spec/lang.md), [programs checked as cases](../../cases/README.md)
and [product keys](../../spec/plan.md#1-products-and-their-keys).

## The front end in Puck

The compiler must read its own [Puck sources](../../src/compiler/front.puck)
before it can build them. It embeds a [seed](../seed/README.md) for this.
When changing syntax, teach the old spelling and the new one together.
Renew the seed and rebuild before using the new spelling in compiler sources
or requiring new exports in [Front.cs](Front/Front.cs).

[Files](../../src/compiler/files.puck) owns one arena per source. A second
arena holds scratch data only until the call returns. The flat syntax tree
uses preorder so each subtree occupies one interval. Each node stores a kind
byte and three 32-bit indices for the next sibling and the first and last
tokens. Index additional tables by the same node numbers.

[Syntax.cs](Front/Syntax.cs) reads that memory in place. Replacing a source
cannot release its arena. Cached products can still point into the old tree.
The last reference to the tree determines its lifetime.

Keep the assembler, decoder and listing on the same [instruction table](../../src/compiler/instructions.puck).
The seed must reproduce itself without building an [executable](../../spec/executables.md)
or running a shader.

## What a program uses

Read `uses` counts as statement executions. A hoisted expression still counts
on each loop iteration. Short-circuited operands can count even when skipped.
The worlds run separately from genesis without input. Node calls into the
library come from [records](../../spec/budget.md). The other sample reads
and formats the library once. Keep the two samples separate.

Number counts group equal values. Name counts keep distinct constants apart.
An instruction annotation matches a value among constants the function or
its callees read. It cannot establish which constant supplied the bits.

Piece counts give overlapping operations to the most costly piece first,
then repeat on the remainder. The [model](../../spec/budget.md) prices each
piece in isolation. Surrounding instructions can overlap it.

`puckc find "max(x, y) - min(x, y)"` asks the other way round: it lists each place whose
code is that expression, how often it runs in a tick, what the operations cost alone and the
machine code that they become. The expression is the left side of a
[rule](../../src/compiler/rules.puck): the letters `a` to `k` are constants and all others any
values, `true` and numbers stand for themselves, and `i64(x)` is a conversion. It is compared
with what the front end makes of the sources, before calls are inlined, where operands may
stand the other way round and values that are equal are one. So a place that says the same in
other operations is not found.

## What a function is like

`puckc facts "leaf and spills > 0" --by bytes src/std` prints a row for each function
that the condition holds for. An unknown word lists the columns. A question that names
`checks` or `dear` shows their source lines, and one that names `same` or `alike` the
functions whose code differs in names only, or in names and numbers. A function that
every caller has the body of is told as it would stand alone: `in its callers`. A time
holds that of what the function calls, so rows cannot be added. `at 100 each` says that
nobody knows how often a loop turns and 100 are taken, and `no limit known` that not even
that gives a time. The reference shows the machine code of each function of the library
that calls nothing and has at most 40 instructions.

## Playing worlds

Worlds in a run share a store and [switch together](../../spec/lang.md#ports).
Use separate output directories for unrelated runs with the same world names.
Resume from the checkpoint’s plan. On edits migrate from what the node
[actually runs](Products/Runs.cs). A refused field never enters the lineage
and needs no retirement. Keep the previous plans and layouts through failed
builds, restarts and momentarily empty files.

## Asking why

Trace the sources that ran. A write counts even if it repeats a value.
For loops, follow the last iteration that wrote the place. A save limits
how far back the trace can go. Across migration keep the old sources and
the switch tick. With no recording, seats are empty and peers send nothing.
A recording gives the question and delivery ticks but omits the remote
decision tick.

| Target | Interpretation |
|---|---|
| `Meadow.flock[3].at` | Current occupant of slot 3 |
| `Meadow.flock[3:1].at` | Generation 1 of slot 3, even after reuse |
| `Grove.flock[id].at` | Saved ID in that instance |
| `Lifts.cars[1].ride.ticks_left` | The current wait’s deadline or condition |
| Compute pass | Follow sampled fields at a tick. Kernel results last one frame. |

`--against` stops at the first difference even if values later agree.
Prefix a directory named in hex with `./` to distinguish it from a seed.

## Renaming

`rename`, `move` and `change` check every program of the checkout, the old
text and the new, without machine code. Modules and references come from the
cache, so only what an edit reaches is checked again. A rename is written if
the new text checks and [nothing but names](Products/Unnamed.cs) differs: the
PIR of each function, what passes show, and what a save can read. A move is
held to the same, wherever its functions now stand. A change alters calls on
purpose, so it is checked and not compared. Not compared: the words of a
stop, links and test blocks (they are checked), the machine code, and the
text outside `.puck`, whose places a rename lists.

## What the next process finds

[Cache](Products/Shelf.cs) entries in `out/kept` use
`SHA-256(tag("puck.kept.v1") ‖ D running ‖ D key ‖ str kind)` as filename.
Prefix the payload with `SHA-256(str filename ‖ payload)`. The running
compiler identity separates builds. Missing or corrupt entries rebuild.

The [solution build](../../Directory.Solution.targets) also prepares a
read-only fallback under `ahead/<running compiler identity>` beside the
compiler. Building one project skips this step.

A [standby process](Products/Standby.cs) can retain [function pieces](../../spec/plan.md#pieces-of-a-function)
across commands in one checkout and build. A concurrent command runs on
its own. Set `PUCK_ALONE=1` to exclude standby when measuring startup.

## Native code

- Startup and thunks run before the [CPU check](../../spec/abi.md#1-the-puck-abi).
  Windows XMM saves at offsets of 1 MiB or more need `UWOP_SAVE_XMM128_FAR`.
  Reserve xmm0 for SHA steps. Use VEX with ymm and clear upper halves at calls.
- Inline only imports whose [bodies travel](../../spec/plan.md#1-products-and-their-keys).
  Plans can rebind other imports. Preserve entry frames, unwind data and
  the frame that owns each stack buffer.
- Include rounding bias when sizing [fixed formulas](../../spec/arithmetic.md#fixed-formulas).
  Even discarded low bits can break a midpoint tie.
- Locate a loop fault after `ret` by decoding `0F B9 05` and its RIP-relative
  displacement. Use module, function and loop ordinal. Line numbers would
  make comments change products.

## Reviewing native passes

- **Control flow.** Identify branches by position because PIR records
  compare structurally. Hoist work across a guard only if its proofs
  still hold. Before selecting a shared continuation for the second
  branch, clear the first branch’s deferred values and addresses.
  A path goes past the tests it [answers](../../src/compiler/shortcuts.puck), but never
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
  when it cannot wrap. Views may overlap. Preserve [load order](../../src/compiler/joins.puck)
  and the width of each read, but for the vector lanes that
  [packed.puck](../../src/compiler/packed.puck) reads or writes as one access
  ([PIR §3.4](../../spec/pir.md#34-words-that-threads-share)). Read no byte
  the program does not. Only `lookup` proves a read stays in an
  immutable table.
- **Allocation.** A result can reuse a dying operand’s register. Check
  every operand and address still to be read before overwriting it.
  Include implicit writes to `rdx`. Check displacements after adding the
  frame offset and for each word of a multiword operand.
- **Flags.** A parallel move that zeros a register with `xor` can destroy
  a pending comparison or carry. Preserve both across moves.
