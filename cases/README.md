# Cases

`puckc check --each cases` checks files independently with their standard
imports. Without expectations, the program and its tests must pass.
Put refusals under `refused/` by code.
The files `near-*` there hold many small modules on one subject instead. Each
module must be refused by itself.
A file under `missing/` is a wish. Its first comment says what the language or a
message lacks, and `// says` what the checker answers today, so the case passes
while it is refused like that. `check --each` counts the wishes behind its
summary. A wish that says nothing fails, since nothing is refused: the compiler
has what it asked for. Once a wish is granted, move the case out: into the folder
above without its expectations, or under `refused/` where the grant is a message.

With `--json`, `check --each` prints the same JSON Lines as `check` and no
summary. Differences from a case, including missing messages and unreadable
page fragments, have code `CASE` and a path without a byte range.

## How they run

`check --each` gives the files to processes of `puckc` itself, one for each
core or as many as `--cores` says, and says what they found in the order of
the files. The number changes the time and nothing else. The files that are
reckoned to take long start first: those with more `// puckc` lines that make
or run worlds (`hand`, `run`, `compose`, `states`), then the longer ones.

`--platform web` runs the tests as WebAssembly beside the native trials, with a case as without one. What a case says
is held against both: of the second, only a code that the first did not tell of that line counts.

If `puckc` itself stops on a file, that file fails and the others are still
checked:

```
cases/deep.puck:
  `puckc` stopped while it checked this, with the code 0xC000001D:
  fault: Sessions.session_did_not_keep_this loop 1 reached its iteration limit
```

This is a fault of `puckc` and says nothing against the program. The code is
what the system gave for the process: Windows has `0xC000001D` for a loop of
`puckc` past its bound, and Linux `0xFFFFFFFF` for whatever ends a process by
a signal. A process that somebody ended from outside leaves the file that it
was checking in the same way, without the line of a fault.
`puckc check cases/deep.puck` stops in the same place with no process around
it.

A run has a folder of its own under `out/each`, so two runs in one checkout
do not meet. It goes with the run. It stays if `puckc` stopped on a file or
a message names a file in it, and then the run says where it is.

## What a case says

What a case says of itself stands in comments, as the lexer reads them: `//` inside a literal is text of the program.
A literal that the lexer refuses is no text of the program, so a mark in it is read as written.

```puck
// edits mend it
module Bag
fn left(bag: u32, taken: u32) -> u32 {
  return bag - taken // says R001 placeholder "Use a wider type"
}
```

- Match exactly the diagnostics that start on the marked line. A standalone
  `// says` applies to the next line without one, or to end of file.
- After the code, optionally specify `fix`, `suggestion`, `placeholder` or
  `no edit`, then quoted fragments of the problem, note, help or what is said
  of another place, with or without commas between them. Separate multiple expectations with commas.
- Where the check finds nothing wrong and another command does, that stands
  right behind the code: `// says W012 by compose fix` composes the worlds, and
  `// says X010 by measure` weighs the blocks of `workload` as `puckc measure`
  does before it times them.
- `// edits mend it` applies edits in rounds. Any remaining diagnostics fail
  the case. Review `--update-cases` output before keeping it; it records current
  behaviour, including mistakes.

## A state from before

`NAME.before.puck` is the program whose worlds ran before `NAME.puck`. A
`migrate` is then checked against its state. Both need the same `world`, by
which the two states find each other. `NAME.before-2.puck` runs behind the
first one, and so on.

## An edit

A line such as `// puckc rename Near.closer is_closer` makes that edit in a
copy of `NAME.puck` in the folder of the run, without these lines. After all of
them the copy has to be what `NAME.after.puck` says, and without that file what it was before them. For a
`check --fix` line the copy is also without what the case says is wrong with it, which `--fix` would keep. `rename`, `move` and
`change` work, and `edit` with `--edits <file>`. Without that file any command that takes a path last does,
such as `// puckc ask Boat.tick --code`: it has to end without an error and leave
the program as it is.
Every such line is judged, also behind one that fails. In a case with expectations `check` succeeds where its messages
match them, so what it says beside them, such as which functions it did not judge, is held with `prints`.
A command works on one thread, unless its line says `--cores`.
A command that writes has `--out out/own`: that stands for a folder which no other
run of the cases has.

## What a command says

Behind the command may stand one of these, with a text in double quotes. The command is what stands in front of the
first of these words outside of quotes.

| Line ends with | The command has to |
|---|---|
| `fails "text"` | end with an error and say the text |
| `prints "text"` | succeed and print the text |
| `prints 2 times "text"` | succeed and print it exactly so often (`1 time`) |
| `prints at least 2 times "text"` | succeed and print it so often or more often |
| `lacks "text"` | succeed and not print it |
| `ran "text"` | succeed, and have run at least once an instruction whose line holds the text |

```
// puckc link --platform windows --out-file out/each fails "it is a folder"
// puckc ask Lows.low_of --code lacks "pextrq"
// puckc ask Sums.total --code --ran ran "vpaddd ymm"
```

A text stands within one line of what the command prints, and `{..}` in it stands for any bytes of that line, as in
`"popcnt {..}qword ptr ["` for an instruction that reads memory into any register. Where a line does not hold, the run
shows what was printed: the lines that have the text for a count or for `lacks` and `ran`, and else all of it.

A listing of `--code` has the lines of the source above their instructions, so take a text that no source line has:
`lacks "sqrtsd"` and not `lacks "sqrt"`.

A line that holds a choice of the compiler fails where the compiler does not make it. Ask of each: would it still
pass if the technique did nothing? A result alone does, since a pass that does nothing leaves results as they were,
and so does an instruction that stands there either way. Where the text of a listing cannot tell, since the code is
there and nothing comes to it, say `ran` with `ask --code --ran` ([the tool](../src/puckc/README.md#what-a-program-uses)):
it counts what the examples, properties and identities of the case run. Only `ran` looks at the counts.

Where no instruction can run alone, a `ran` line is neither passed nor failed. `check --each` counts such lines at its
end and names each.

A case for a pass has a line `// puckc check --passes`, since plain `check` runs no pass. Its blocks hand the pass
numbers that are not known before they run: a `property` draws them. Say what is expected in a way that the same pass
does not make into the same code, such as an array or the rows of a table, or a fault can change both alike.

`check` runs the tests of a case and makes no image of it, so a pass that runs
for an image alone is not tried by them. `// puckc build` has the case built as
well.

## Pages

`puckc check --each <path>` checks fenced `puck` blocks in the named page
or directory tree. In a `puck` fence, `module` after comments
starts a complete case. Otherwise each blank-line-separated paragraph
must parse as module items, state or world members, or function statements.
Use `...` for omitted code in fragments.

## Explanations

The folder `explain` has the programs that `puckc explain` shows, one for each
case of a code, as `L001.puck` or `T011.stack.puck`. They teach, so each is as
short as it can be and still reads as a program. The sentence of each code
stands in [the compiler](../src/compiler/said.puck), which does not compile
without it.

A program there is a case like any other. Put `// says` behind the line that is
wrong and `// edits mend it` at the end, so that the lines keep their numbers:
`explain` shows the program without them. With `// edits mend it` it shows what
the edits make. Where the compiler has no edit, or one that only puts a `0` in
the place of what the author means, leave that line out and write the program
that is right into `CODE.fixed.puck`. That is checked by the same command and
with the same state from before.

`puckc explain --check` checks all of them as `check --each` does, and that each
case of a code has its program, each program says its own code and shows how it is
right in one way, and no other file lies there.
