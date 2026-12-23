# Cases

Add a file for each language test. `puckc check --each cases` checks
files independently with their standard imports. Without expectations,
the program and its tests must pass. Put refusals under `refused/` by code.
Keep a reproducer of a missing rule in `missing/` until the compiler accepts
it, then move it out and remove the expectations.
`puckc both cases/refused` asks the checker in Puck about each refused case.
It fails if that checker takes one.

## What a case says

```puck
// edits mend it
module Bag
fn left(bag: u32, taken: u32) -> u32 {
  return bag - taken // says R001 placeholder "nonnegative"
}
```

- Match exactly the diagnostics that start on the marked line. A standalone
  `// says` applies to the next line without one, or to end of file.
- After the code, optionally specify `fix`, `suggestion`, `placeholder` or
  `no edit`, then quoted fragments of the problem, note or help. Separate
  multiple expectations with commas.
- `// edits mend it` requires repeated rounds of edits to produce a valid
  program. Review `--say` output before keeping it; it records current
  behaviour, including mistakes.

## Pages

`puckc check --each` checks fenced `puck` blocks in `README.md`, `cases/`,
`spec/`, `design/`, or any given page. In a `puck` fence, `module` or `raw module` after comments
starts a complete case. Otherwise each blank-line-separated paragraph
must parse as module items, state or world members, or function statements.
Use `...` for omitted code in fragments.

## Explanations

Pair `CODE.puck` with `CODE.fixed.puck` under [explain](../explain/says.txt).
Add the same suffix to both for a named case, as in `T011.stack`.
