# What a binding decides, tried against the kept cache

2027-01-02, on the desktop with an RTX 2060 (i5-8400, no ISA 2, Windows 11). Nothing here is timed.

BASE is 4e50a47290. NARROW is the newest commit of `narrow-targets`, c4b8235ce8. FIRST is the one before it, 42973a462f.
Each ran with the compiler that the seed of its own worktree made (`seed --make`).

**NARROW is not ready: in two kinds of edits `check` passes what an empty cache refuses, and BASE refuses it.**
The old 30 rows say the same as with BASE. Killed commands and two commands at once did no harm.
BASE itself has two wrong passes of its own, and refuses some right programs when they are checked again.

## Differences that the prototype brought

### 1. A program chooses another target: a wrong pass (rows 47 and 64)

Smallest program: 64 in [row.txt](row.txt), two files. What was said: [kept](64-kept.txt), [empty](64-new.txt).

```puck
target Dock { chip x86_64 isa baseline abi win64 format pe_console entry exit bind Port = First }
target Quay { chip x86_64 isa baseline abi win64 format pe_console entry exit bind Port = Second }
program Trial { target Dock entry Top }        // the edit: target Quay
```

`Top` stands in another file, with `example { asked() == 5 }`, which is false with `Second`. The kept cache ends with 0, also
when it is checked once more. An empty one gives X004, and BASE does so with either. `link` is right: its program gives 6.

Cause, from reading: `Facts.binds` takes the tokens of `.Target` and `.Binding`. The line `target Quay` of a *program* is in neither, so no
stamp has it. All that `compose` takes from a program should be in `binds`: `target`, `entry`, the bindings and the instances.

### 2. A provider teaches something of a shared type: a wrong pass (rows 56 and 65)

Smallest program: 65, three files. What was said: [kept](65-kept.txt), [empty](65-new.txt).
The bound provider begins to say where a view in `Shelf.Rows` lies. That makes `Reader` wrong, which names neither the provider nor
the interface. The kept cache ends with 0, also the second time. An empty one gives E019, and so does BASE. `link` refuses it with either.

**The correction in c4b8235ce8 brought this pass.** With FIRST `check` refused it with E019, and only the line "nothing is tried of what names a module with a mistake" was missing, as in the old row 23.

Cause, from `--cache-report` and reading: `Reader` falls as it should, and is checked again alone. `decide` now marks each file with a binding as
reached, and with it the provider. `taught` is only for sources that are *not* reached, since those that are reached were taken to be
read. Nothing asked leads to this one, so nobody reads it and nobody passes on what it learned. The report says "0 only for what they learned", where
the old row 23 has 1.

### FIRST only

Rows 31, 32, 36 to 38, 41, 42, 45, 49 to 51, 55, 58 to 60 and 63 differed with FIRST and not with NARROW: the known fault, that a file with a binding was not read again.
It mostly refused right programs, also unchanged ones at the second check.

## Differences that BASE has too

NARROW says the same as BASE in each of these, word for word.

| Row | What the kept cache does | Empty cache |
|---|---|---|
| **62** | **Wrong pass.** As 47, but the program binds nothing. It chooses `Quay`, and the check ends with 0 | X004 |
| **44** | **Wrong pass, with no edit.** A program binds `Port` twice. The first check refuses it, the second and third end with 0 ([kept](44-kept-base.txt), [empty](44-new-base.txt)) | W012 each time |
| 43 | A binding is gone. The second check no longer says W012, and still ends with 1 for the false example | W012 and X004 |
| 46 | **A right program is refused, with no edit.** Two targets, and the reader takes a constant of `Target`. The second check gives N004, "Unknown module `Target`" | passes |
| 54 | The same for an instance, `mine = Store(Port = First)`, in a program without a binding | passes |
| 61 | The same for a target constant that asks a module named `numbers`, without a capital: "STOP: Report this puckc bug" | passes |
| 64 | BASE only, in the second check of the wrong program: X004 with "The block stopped early" in place of "Observed 6 is not 5" | X004 |

62, 46 and 54 have one cause, from reading: a file counts as one that configures others only with a target or a `bind` in it
(`SourceFacts.of_tree`, `Sourcing.add_read`). A program that has only `target X` or an instance is in no stamp of others, and once it is known it is not
read again. The mend for 47 would cover these if it takes every program. For 61: `of_tree` takes a name in a target as one that leads only if it has
a capital. The cause of 44 and 43 I did not look for. 44 with everything in one file is refused each time.

## The rows

Each row plays a, b, b, a, a with one cache of its own, and each of the five `check` and `link` is held against an empty cache.
Steps 3 and 5 change nothing. "Differs in 2" means that step 2 was not the same.

| Row | The edit shows | BASE | NARROW |
|---|---|---|---|
| 31-other-provider | yes | same | same |
| 32-provider-body | yes | same | same |
| 33-provider-range | yes | same | same |
| 34-provider-effect | yes | same | same |
| 35-provider-fills-a-struct | yes | same | same |
| 36-target-constant | yes | same | same |
| 37-target-constant-by-another | yes | same | same |
| 38-target-constant-by-its-own-file | yes | same | same |
| 41-program-overrides | yes | same | same |
| 42-override-changes | yes | same | same |
| 43-binding-goes | yes | differs in 3 | differs in 3 |
| 44-binding-twice | yes | differs in 3 | differs in 3 |
| 45-other-target | yes | same | same |
| 46-other-target-without-a-binding | yes | differs in 3, 4, 5 | differs in 3, 4, 5 |
| 47-other-target-binds | yes | same | differs in 2, 3 |
| 48-target-by-the-command | yes | same | same |
| 49-provider-through-two | yes | same | same |
| 50-interface-by-a-callee | yes | same | same |
| 51-interface-by-a-test | yes | same | same |
| 52-interface-by-a-link | yes | same | same |
| 53-provider-behind-a-link | no | same | same |
| 54-instance | yes | differs in 3, 4, 5 | differs in 3, 4, 5 |
| 55-instance-beside-a-binding | yes | same | same |
| 56-provider-teaches | yes | same | differs in 2, 3 |
| 57-second-target-comes | yes | same | same |
| 58-reader-under-a-target | no | same | same |
| 59-reader-under-a-program-with-a-target | no | same | same |
| 60-reader-stays-wrong | yes | same | same |
| 61-target-constant-by-a-small-name | yes | differs in 3, 4, 5 | differs in 3, 4, 5 |
| 62-other-target-binds-and-no-more | yes | differs in 2, 3 | differs in 2, 3 |
| 63-instance-tries-its-own-test | yes | same | same |
| 64-smallest-of-47 | yes | differs in 3 | differs in 2, 3 |
| 65-smallest-of-56 | yes | same | differs in 2, 3 |

"No" is right for 53, 58 and 59: there an edit that may not show does not. Rows 39 and 40 are gone, since an empty cache refuses them already:

- `const text: [u8] = file("note.txt")` in a target is refused (N004), though the file is there. So nothing can hang on such a file.
- `const size: u32 = Port.size(n = 4)` in a target that binds `Port` ends with "STOP: Report this puckc bug", in BASE too.

The old 30 rows with NARROW: [as with BASE](old-rows-said-c4b8235ce8.txt), word for word in that summary. 28 are the same and 24 may not show. 23 still lacks its line.

## Killed while it writes, and two at once

With NARROW. [What was said](killed-said.txt).

- **18 tries, and 15 kills landed**: 7 of `check`, 8 of `link`. The other three commands had ended. 11 kills left a draft (`verdicts.<number>.new`)
  that was not yet in its place, and 4 came between two files. Afterwards `check` and `link` of the wrong and of the right version said
  what an empty cache says, each time.
- No kill caught a draft that was half written: all had their full size. From reading, nothing reads a draft, so a half one should do no harm.
- **These drafts stay.** Five more commands with the same cache did not remove them.
- **12 pairs at once**, `check` and `link` mixed, on two versions of one program, six with an empty cache and six with a filled one: all the same afterwards, no draft left and
  no line about the cache.

## To play it again

From the root of a worktree of its own:

    bash <this folder>/play.sh <this folder>/row.txt <puckc> <folder for its files>
    bash <this folder>/play.sh <this folder>/row.txt <puckc> <folder for its files> '^6[45]'
    pwsh -File <this folder>/killed.ps1 <puckc> <that folder>/row/32-provider-body <another folder>

These are scripts beside `puckc`, since no command of it holds a kept cache against an empty one over edits.

## Not run

- BASE and FIRST with `killed.ps1`, since NARROW showed no difference there. A full disk, and a power cut.
- A world or a node that binds, `image`, and a target that only the library gives (`targets/`).
- The same program with fewer files named in the command, which decides whether a target's binding applies.
- Blanks and line ends in a target, which `binds` leaves out. I found no edit of them that keeps the tokens and changes the meaning, and did not search for long.
- The compiler and the library as a program. `--cache-verify`. `check --platform web` and `--passes`.
- As asked: measurements of the card, timings, other worlds, cases, states, and whether the compiler makes itself.
