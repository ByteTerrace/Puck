---
name: puck-vnext
description: Use for work on the Puck compiler, engine, standard library, worlds or language reference.
---

# Writing Puck

## Before editing

With the [puck MCP tools](../../../src/puckc/README.md#coding-agents) use `rename`, `ask` and `check`, and `puckc` for any
other command. Write no script around `puckc`. Without MCP the same commands work in a shell.

- To rename a declaration, parameter or local, use `puckc rename`.
- For a new parameter list, use `puckc change`. It can leave errors to fix.
- To put a declaration in another module, use `puckc move`.

Give these tools the programs that use the declaration, separated by `--and`.
Without paths they take the engine programs and worlds. They can edit imported modules too.
[Review references](../../../src/puckc/README.md#renaming) outside Puck separately.

Use `puckc ask Name` for exports and `puckc ask Name.function` for callers.
Ask about an enum variant to find matches that take it through `else`.
To find functions by type, give `puckc reference` the smallest useful file or directory.

See [syntax](../../../spec/syntax.md), [porting traps](references/habits.md)
and the [library guide](../../../src/std/README.md).
The [worked module](references/module.md) shows how to specify a result
independently of the code and test when an operation must fail.

## Tests

Run `puckc check <path>` on changed Puck sources. Use `--each` for separate
[cases](../../../cases/README.md). To check formatting without rewriting files, use `puckc format --check`.
After changing links, headings or file names, run `puckc links`.

- Before a merge, add `--web --invited --why` to the check.
- For compiler changes, add `--invited --scribble`, plus `--passes` for optimization
  passes and `--why` for the checker. Then run `puckc seed` to rebuild the [seed](../../../bootstrap/seed/README.md).
  To check whether a pass preserves results beyond the test inputs, use `puckc proofs --passes` on the file.
- After changing diagnostics or their examples, run `puckc explain --check`.
- After changing [what a save reuses](../../../src/puckc/README.md#what-a-save-does-again),
  run `puckc edits`. Use `--cache-report` to investigate unexpected rebuilds
  and `--cache-verify` to check a suspected stale result against a fresh build.
- After a change to a module that threads share without a lock, link and run
  [threadtrials](../../../tests/threadtrials/threadtrials.puck), whose head has the commands.

### Only on request

Run no suite unless the owner asks, even at merge or in the background.
This includes records, the price board, planted mistakes, timings and a second platform.

- To find mistakes a module's properties and examples miss, use `puckc plant` on its file.
- For a world that takes input, `puckc hand <world> --watch <Module.field> --seeds 40` plays it with
  [random players](../../../src/puckc/README.md#random-hands).
- For world regressions, `puckc states` checks [final states](../../../spec/states.txt),
  [replays](../../../spec/input.md#a-test-of-a-world), both WebAssembly forms and live edits.
  Use `--keep` only for intended changes. Review the states and replays it updates
  and explain why in the commit.

## When the checker refuses code

`puckc explain T011` lists cases. `puckc explain T011.stack` shows a correction.
See [diagnostics](../../../spec/lang.md#diagnostics) before applying fixes with `check --fix`.

A refusal can mean a missing proof. Check the [range](../../../spec/lang.md#how-the-checker-infers-ranges)
at the failing operation. Changing the domain, clamping a result or replacing a zero
divisor with one changes the contract. For a real miss, the caller can handle
[failure](../../../spec/lang.md#failure).

## Worlds

Use the [puck MCP tools](../../../src/puckc/README.md#coding-agents) to inspect a live world.
For pictures, start it with a window. Without MCP, send the same
[console lines](../../../spec/console.md) to `puckc run` on standard input.
For a run that ends on its own, use `--ticks`. Use a separate `--out` to protect an existing save.

Use [puckc why](../../../src/puckc/README.md#asking-why) for a stopped world or an unexpected
field value. Add `--against` to find the first difference, and leave the field out to have every
field that differs named. For player input, give it the replay.
Use `puckc replay` to turn a run made with `--record` into a readable test.

## Performance

Use `puckc profile` to find hot lines in a run. Inspect their
[instructions](references/loop.md) with `puckc ask` and `--code`.
Use `puckc measure` to time a [workload](../../../spec/lang.md#what-a-function-usually-gets)
on this processor. Changing its inputs changes the question.
See `puckc help compiler` for tools such as `puckc facts` to find spills.
