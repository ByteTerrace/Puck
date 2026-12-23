# puckc

See [language rules](../../spec/lang.md), [programs checked as cases](../../cases/README.md)
and [product keys](../../spec/plan.md#1-products-and-their-keys).

## The front end in Puck

The [seed](../seed/README.md) lets the compiler read its own [sources](../../src/compiler/front.puck).
The checker in Puck decides in every command what compiles. If it stops with
neither code nor a message, the command ends with `CHK01` and the place.
That is a fault of puckc, not of the program.
Only `puckc both` uses the C# checker (`Program.ByCSharp`), and the law
front/one-declaration, which is about what that checker keeps. The checker in
Puck makes the seed that holds it, and the other laws take their modules from
it. Keep the language frozen until the C# checker is deleted.
Add new front-end exports to the seed before [C#](Front/Front.cs) calls them.

[`puckc both`](Products/Both.cs) compares the two checkers' output.
[`puckc both --run`](Products/Both.Run.cs) can run a mixture. It keeps C#
functions where the Puck checker supplies no compatible replacement. A
passing run alone cannot establish which checker supplied a function.

The laws use the checker named by `PUCK_BOTH` when set, otherwise the embedded seed.
The [formula law](../Laws/FormulaLaws.cs) uses `Front.check` for machine code and
requests `Asked.Witness` for a separate run of the original operands and bounds.
It shares the [exact arithmetic](../Laws/StepWitness.cs) of `front/ranges-hold` and `front/proofs-hold`.
The checker records claims before it splits wide numbers, on the paths where they hold.
A stopped check cannot supply code from C# to make the law pass.

Keep a build that still has the C# checker. Use it to write the answers
for the sources you are about to compare. Writing uses that build's parser
and does not run the checker in those sources. For example, run

```
puckc both --write out/original cases/arms.puck
puckc both --against out/original cases/arms.puck
puckc both --run --against out/original cases/arms.puck
```

Use the current build for the last two commands. With no paths the commands
cover the compiler and its imports. Give each collection its own folder.
If a source or import changes, write the answers again. `sources.txt`
lists the source digests, module files and refusals for each program.
Each module has a product with its interface and state layout, unoptimized
PIR with statement locations, and the private and test signatures from
`ModuleProduct.Internals`. Test bodies can require extra versions of a function
and have their own PIR. Times go to standard error so the comparison on
standard output can be checked as text. When a case declares worlds, the folder
also holds the original plans and their objects. The reference player
runs these for the same ticks as the freshly compiled case. Use a trusted
comparison folder, since these objects contain executable code.

On refused programs, [`puckc both cases/refused says`](Products/Refusals.cs)
compares the messages and edits from Puck with the cases. The scanner,
parser, world declarations and checker use [Said.Book](../../src/compiler/said.puck).
An ordinary check stops at the first fault of an item. Only a failed item
is checked again to write messages while its names and proofs are available.
A trial that is abandoned withdraws its messages too. Keep the words and
edits together by subject, as in [TellRanges](../../src/compiler/checker/tell_ranges.puck).
Leave gaps in the checker in [Reasons](../../src/compiler/checker/reasons.puck).

[Files](../../src/compiler/files.puck) owns one arena per source. A second
arena holds scratch data only until the call returns. Preorder makes each subtree a
contiguous interval. Index side tables by the same node numbers.

[Syntax.cs](Front/Syntax.cs) reads that memory in place. Replacing a source
cannot release its arena. Cached products can still point into the old tree.
The last reference to the tree determines its lifetime.

Keep the assembler, decoder and listing on the same [instruction table](../../src/compiler/instructions.puck).
Seed generation must work without linking an [executable](../../spec/executables.md)
or running a shader.

## What a program uses

[`puckc ask`](Products/Ask.cs) can list a module from syntax alone. For a
specific declaration it narrows the check to potential uses and their
dependencies. A lookup cannot certify the whole program.

Read `uses` counts as statement executions. A hoisted expression still counts
on each loop iteration. Short-circuited operands can count even when skipped.

Number counts group equal values. Name counts keep distinct constants apart.
An instruction annotation matches a value among constants the function or
its callees read. It cannot establish which constant supplied the bits.

`puckc find` matches the left side of a [rule](../../src/compiler/rules.puck)
before inlining. Repeated letters match equal values. `a`–`k` match only
constants. It allows commutation but does no algebraic simplification.

## What a function is like

In `puckc facts`, `same` compares code and `alike` ignores numeric differences.
`in its callers` means the estimate treats an inlined function as a separate
call. `--sizes` skips timings and run counts, so it can miss functions
that appear only in callers.

Compiler and node estimates reuse one time for calls with the same arguments
across callers. The build cache keeps estimates until the function or a
callee changes. See [how to read estimates](../../spec/budget.md#reading-an-estimate).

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

`rename`, `move` and `change` check the programs in scope before and after
the edit. A [rename or move](Products/Unnamed.cs) must preserve function PIR,
pass output and save compatibility up to names. This comparison excludes
stop messages, links, test blocks and machine code. `change` deliberately
rewrites calls and requires only a successful check. Review references
outside `.puck` files separately.

## What the next process finds

[Cache](Products/Shelf.cs) entries in `out/kept` use
`SHA-256(tag("puck.kept.v1") ‖ D running ‖ D key ‖ str kind)` as filename.
Prefix the payload with `SHA-256(str filename ‖ payload)`. The running
compiler identity separates builds. Missing or corrupt entries rebuild.

The [solution build](../../Directory.Solution.targets) also prepares a
read-only fallback under `ahead/<running compiler identity>` beside the
compiler. A project build skips this step.
If preparation fails, the first run builds the missing products.

A [standby process](Products/Standby.cs) can retain [function pieces](../../spec/plan.md#pieces-of-a-function)
across commands in one checkout and build. A concurrent command runs on
its own.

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
