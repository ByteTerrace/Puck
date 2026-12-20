# puckc

Run `puckc` for syntax. Separate complete programs with `--and`.
Without paths, source queries and refactorings cover
[the built-in programs](Products/Ask.cs) and each world.
See [diagnostics](../../spec/lang.md#diagnostics) for applying fixes.

## Playing one world

Give `puckc run <path>` one world and its modules. For worlds with the
same name, use separate `--out` directories to keep saves apart.
See [the ferry](../../spec/author.md#change-speed-during-a-crossing)
for live edits and headless play.

Resume composes against the plan in the checkpoint, even if the last
edit was published too late for the node to take it.

## Changing several files

- Convert related files together.
- Include a `rename` command in the commit so a merger can rerun it first.
  It preserves [saved names](../../spec/layout.md#5-field-identity-and-lineage)
  and checks for unchanged machine code.
- `change` writes even if bodies still need repairs. Review conversions
  from addresses to views. `move` writes only a checking program.
  Neither compares machine code.

## Building

An OS import alias is local to its module. Matching imports share a slot
under the [executable rules](../../spec/executables.md).

`compose` and `serve` start from plans in `<dir>/w` and layouts in `<dir>/o`.
A refused edit leaves them intact across restarts. Never publish an empty
snapshot during a save.

## What the next process finds

`check`, `build`, `compose`, `serve` and `run` leave on a [shelf](Products/Shelf.cs) in the checkout's
`out/kept` what they made, and begin with what lies there: each module's products with the
[questions](../../spec/plan.md#1-products-and-their-keys) that it rests on, machine code and shaders by the hashes of their
functions, which examples were right and held, sources that had nothing wrong, the node and the launcher. Nothing
else is kept, since the rest costs less to make than to read.

The name of a file is the hash of the compiler that runs, of what the file is and of its key, so another build of puckc
finds nothing. Each library says which it is by the module id that it was loaded with, and .NET its version. A file has the hash of its name and bytes in front. One that is damaged, cannot be read or cannot be written is
made from the source again without a word. Over 256 MiB, what was used longest ago goes until half is left.
Delete the folder at any time.

`ask`, the refactorings and the laws make everything anew.

## Native code

Keep startup and thunks safe before the CPU check. Guard XGETBV with OSXSAVE.
Windows thunk saves at displacements of 1 MiB or more need `UWOP_SAVE_XMM128_FAR`.
Reserve xmm0 for SHA steps. In functions using ymm registers use VEX encodings
and clear upper halves at call boundaries.

Inline across modules only what [travels](../../spec/plan.md#1-products-and-their-keys). An image's other imports
can be rebound by a plan. Keep entry frames and unwind data. Charge the code that actually runs.
Keep stack buffers in the frame whose return ends their lifetime.

For [fixed formulas](../../spec/arithmetic.md#fixed-formulas) keep
[range proofs](Front/Formula.cs) and [lowering](Lower/Formulas.cs) in
agreement. Include the rounding bias when sizing intermediates. Even
when only a wrapped word survives, lower bits can break a midpoint tie.

An unproved loop bound can fault after the last `ret`. Decode `0F B9 05`
plus a RIP-relative displacement to find `Module.function loop n`.
Line numbers would make comments change products.

The source limit is 1,048,576 UTF-16 units. A compile reports at most
200 diagnostics across all modules. The managed heap limit is 512 MiB.

## Reviewing native passes

- **Control flow.** Identify arms by position. PIR records compare
  structurally, so two different arms can compare equal. Move work
  ahead of a guard only if its proofs still hold there. When selecting
  a continuation for both arms, clear the first arm’s deferred values
  and addresses before selecting the second.
- **Comparisons.** Reverse the branch on the original result. Opposite
  ordered relations are both false for NaN.
- **Constants.** [A call that is given only constants](Lower/WorkedOut.cs) is run by the interpreter while the module compiles. Only
  simulation code is: node code may ask the processor. A call that faults or takes 65,536 steps stays a call.
- **Addresses.** Fold narrower arithmetic into a 64-bit address only
  when it cannot wrap. Views may overlap. Preserve [load order](X64/Joins.cs)
  and the width of each read. Only `lookup` proves a read stays in an
  immutable table.
- **Allocation.** A result can reuse a dying operand’s register. Check
  every operand and address still to be read before overwriting it.
  Include implicit writes to `rdx`. Check displacements after adding the
  frame offset and for each word of a multiword operand.
- **Flags.** A parallel move that zeros a register with `xor` can destroy
  a pending comparison or carry. Preserve both across moves.

## Laws

See [build and laws](../../README.md#build-and-laws).
[`front/examples`](../Laws/ExampleLaws.cs) runs examples in engine
sources in the interpreter and a separate native process. Use
`puckc check` on other sources. Each example has ten million PIR
instructions including terminators. Native execution charges a region
on entry.
