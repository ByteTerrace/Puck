# Cases

`puckc check --each cases` checks files independently with their standard
imports. Without expectations, the program and its tests must pass.
Put refusals under `refused/` by code.
The files `near-*` there hold many small modules on one subject instead. Each
module must be refused by itself; `puckc both` judges each apart.
Keep a reproducer of a missing rule in `missing/` until the compiler accepts
it, then move it out and remove the expectations.
`puckc both cases/refused` asks the checker in Puck about each refused case.
It fails if that checker takes one. The separate `says` count compares the
messages and repairs that Puck supplies with the expectations below.
It includes parsing and world declarations even when the module checker
has no part in the refusal.
`puckc both cases/refused says` lists the differences with both reports.
For `refuses`, a stop decides whether Puck refused the module. Each message
with the same code and line as a C# error accounts for one occurrence.
An error without a matching message is compared with the stop itself.
Name a file to see both reports even when the case passes. An edited case
that still stops the checker has not been mended.

## What a case says

```puck
// edits mend it
module Bag
fn left(bag: u32, taken: u32) -> u32 {
  return bag - taken // says R001 placeholder "Narrow the operands"
}
```

- Match exactly the diagnostics that start on the marked line. A standalone
  `// says` applies to the next line without one, or to end of file.
- After the code, optionally specify `fix`, `suggestion`, `placeholder` or
  `no edit`, then quoted fragments of the problem, note or help. Separate
  multiple expectations with commas.
- `// edits mend it` applies edits in rounds. Any remaining diagnostics fail
  the case. Review `--say` output before keeping it; it records current
  behaviour, including mistakes.

## A state from before

`NAME.before.puck` is the program whose worlds ran before `NAME.puck`. A
`migrate` is then checked against its state. Both need the same `world`, by
which the two states find each other. `puckc both --run` plays the program
before and compares what both checkers' `migrate`s make of its state after
each tick.

## Pages

`puckc check --each <path>` checks fenced `puck` blocks in the named page
or directory tree. In a `puck` fence, `module` or `raw module` after comments
starts a complete case. Otherwise each blank-line-separated paragraph
must parse as module items, state or world members, or function statements.
Use `...` for omitted code in fragments.

## Explanations

Pair `CODE.puck` with `CODE.fixed.puck` under [explain](../explain/says.txt).
Add the same suffix to both for a named case, as in `T011.stack`.
