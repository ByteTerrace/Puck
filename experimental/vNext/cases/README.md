# Cases

`puckc check --each cases` checks files independently with their standard
imports. Without expectations, the program and its tests must pass.
Put refusals under `refused/` by code.
The files `near-*` there hold many small modules on one subject instead. Each
module must be refused by itself.
Keep a reproducer of a missing rule in `missing/` until the compiler accepts
it, then move it out and remove the expectations.

With `--json`, `check --each` prints the same JSON Lines as `check` and no
summary. Differences from a case, including missing messages and unreadable
page fragments, have code `CASE` and a path without a byte range.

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
which the two states find each other.

## An edit

A line such as `// puckc rename Near.closer is_closer` makes that edit in a
copy of `NAME.puck` under `out/edited`, without these lines. After all of
them the copy has to be what `NAME.after.puck` says. `rename`, `move` and
`change` work. Without that file any command that takes a path last does,
such as `// puckc find "y << n"`: it has to end without an error and leave
the program as it is.

## Pages

`puckc check --each <path>` checks fenced `puck` blocks in the named page
or directory tree. In a `puck` fence, `module` or `raw module` after comments
starts a complete case. Otherwise each blank-line-separated paragraph
must parse as module items, state or world members, or function statements.
Use `...` for omitted code in fragments.

## Explanations

Pair `CODE.puck` with `CODE.fixed.puck` under [explain](../explain/says.txt).
Add the same suffix to both for a named case, as in `T011.stack`.
