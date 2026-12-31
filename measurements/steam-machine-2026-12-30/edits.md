# What a one-line edit costs `check --program puckc`

Steam Machine, Zen 4, 2026-12-30, all 12 threads, nothing else running. Each run starts from a copy of the same filled cache. Three
runs of each; time is the least and the greatest, memory the greatest. One file changes, `src/std/text/texts.puck`:

- **comment**: one word in the comment of `ends_with`.
- **body**: `end > 0` becomes `end >= 1` in `trimmed_end`; in the 4070's tree in `trimmed_end_where`, where that loop now is.
- **signature**: `starts_with` gets a block argument that can be left out, `noted: fn(count: u64) = none`, and a line that calls it. In
  landing 154 a search finds `.starts_with(` in 73 files of `src`. No caller changes. So this one edit is two lines.

| Compiler | Sources | cold | nothing | comment | body | signature |
|---|---|---|---|---|---|---|
| landing 154, 15367f75a5 | its own | 66.4 s, 4072 MiB | 0.31 s, 163 MiB | 8.17 to 8.22 s, 934 MiB | 33.4 to 33.7 s, 3068 MiB | 34.1 to 34.2 s, 3093 MiB |
| the five for landing 156, 9f9797a89a | of 154 | 66.0 s, 4044 MiB | 0.27 s, 120 MiB | 7.92 to 8.15 s, 889 MiB | 31.7 to 31.8 s, 2894 MiB | 32.2 to 32.5 s, 2903 MiB |
| the 4070's head, c9392181c2 | its own | 66.7 s, 4176 MiB | 0.29 s, 133 MiB | 8.05 to 8.24 s, 958 MiB | 31.8 to 32.3 s, 2992 MiB | 32.6 to 32.8 s, 3002 MiB |

The cold runs are one each. The 4070's tree is larger (776 files against 750), so its row stands beside the others and is no exact comparison.

## What is done again

From `--cache-report` and `--trace`, first run of each:

| | files to check | files read | memory summaries made | runs of blocks made anew |
|---|---|---|---|---|
| 154, comment | 1 | 684 | 679 | 192 |
| 154, body | 635 | 723 | 1458 | 1655 |
| 154, signature | 653 | 725 | 1458 | 1684 |
| the five, signature | | | 1422 | |
| 4070, cold | all | | 1570 | |
| 4070, comment | 1 | 698 | 714 | 200 |
| 4070, body | 615 | 725 | 1468 | 1579 |
| 4070, signature | 632 | 729 | 1474 | 1610 |

**The memory summaries are all made again**, one for each module read, also after a change in a comment. The line of the trace says
"kept" for files, blocks and native runs, and for summaries it never does. After a body edit there are 1468 of the 1570 of a cold run.

## The three stages that take most

| | first | second | third |
|---|---|---|---|
| 154, comment, 8.17 s | read 7.30 | run the blocks 0.18 | the same as machine code 0.13 |
| 154, body, 33.4 s | read 18.4 | check 4.5 | run the blocks 3.2 |
| 154, signature, 34.2 s | read 18.6 | check 4.6 | run the blocks 3.2 |
| 4070, comment, 8.24 s | read 7.38 | run the blocks 0.19 | the same as machine code 0.15 |
| 4070, body, 32.3 s | read 18.1 | check 4.6 | run the blocks 3.0 |
| 4070, signature, 32.6 s | read 17.9 | check 4.7 | run the blocks 3.1 |

- After a comment, `read` is 89 percent of the time. Of the 21.3 s of work on modules in it, 15.5 s are memory summaries. That of
  `Bodies` alone takes 2.5 s on one thread, so the stage cannot be shorter than that while it is made.
- `read` has about three threads at work of twelve.
- After a body or a signature, `read` is 55 percent.

## What follows from it

- The stamp over tokens and the key of a verdict do not show in these three edits: a comment costs 8.2 s on the 4070's head as on 154. Why the
  file with the comment is still "to check" and 698 are read for it, I did not look into.
- What would gain most is to keep the memory summaries of modules whose own text and whose imports' summaries are as they were. It is
  the largest part of the largest stage in all three edits.

The raw rows are in [edits](edits): `rows.jsonl` with time and peak of each run, and the reports of the first run of each. A script in Python and one for
the shell ran the commands and took time and peak, since `puckc` has nothing that repeats a command and tells its peak in a file. The edits were planted with `sed`.

## Only the sources that learned of a type that is read

The same edits on the tree with landing 156 (776 files), before and after [Verdicts.decide] asks whose types a source learned of. Until then
it read every source that had learned of any type, 165 of them, with all that these lead to. Three runs each, all of one compiler and then all of
the other, least to greatest:

| | nothing | comment | body | signature |
|---|---|---|---|---|
| before | 0.28 s | 7.93 to 8.11 s, 963 MiB | 31.6 to 32.1 s | 32.3 to 32.9 s |
| after | 0.29 s | **0.82 to 0.83 s, 215 MiB** | 32.3 to 32.5 s | 32.7 to 33.0 s |
| files read after | 0 | 13 of 776 | 722 | 727 |

A body or a signature of `Texts` reaches 615 to 632 files that have to be checked again, so nothing is gained there. The same checks and the same runs of
blocks are made as before; the one percent more is of the machine, since the runs were not in turns.

**`Texts` is the good case.** A comment at the end of four other files, three runs in turns:

| File | before | after | files read, before and after | of these for what they learned |
|---|---|---|---|---|
| `src/puckc/partings.puck` | 7.78 to 7.94 s | 7.67 to 7.86 s | 698, 659 | 165, 42 |
| `src/compiler/checks/lifetimes.puck` | 7.87 to 7.91 s | 7.35 to 7.38 s | 698, 561 | 165, 35 |
| `src/std/collections/supplies.puck` | 7.81 to 8.06 s | 7.43 to 7.47 s | 698, 561 | 165, 1 |
| `src/std/maths/solver.puck` | 7.92 to 8.04 s | 7.31 to 7.47 s | 698, 561 | 165, 1 |

One source that learned something is enough to read 561 files, since all that it leads to is read with it. What it learned is in the cache already, as
the words of a row. A check that took these words in place of the source would not have to read it.

Cached and cold say the same, byte for byte and with the same exit code, after nine edits one on top of the other: a comment, a comment lower
down, a body, a signature, a member of `Supplies.Supply`, a new type, an import, the import gone again, and an import of nothing. What each
read is in [decide](edits/decide).

## What others learned comes from the cache

Before: 08c71b6c30. After: 5ec6111d8e, which hands a check what others learned of its types as the cache has it, and reads none of them for
that. A comment at the end of one file, 778 files in all, the two compilers in turns, three runs each, least to greatest. Each began
with a copy of a cache that its own compiler filled from these sources.

| File | all threads, before | after | thread 4 alone, before | after | peak on all threads |
|---|---|---|---|---|---|
| `src/puckc/partings.puck` | 11.98 to 12.47 s | 1.61 to 1.63 s | 25.21 to 25.24 s | 2.22 to 2.23 s | 951 to 277 MiB |
| `src/compiler/checks/lifetimes.puck` | 11.55 to 11.86 s | 1.59 s | 23.36 to 23.38 s | 1.95 to 1.97 s | 827 to 217 MiB |
| `src/std/collections/supplies.puck` | 11.58 to 11.87 s | 0.68 to 0.71 s | 23.63 to 23.65 s | 1.13 to 1.14 s | 854 to 197 MiB |
| `src/std/maths/solver.puck` | 11.68 to 11.85 s | 0.62 to 0.63 s | 23.11 to 23.19 s | 0.69 s | 840 to 188 MiB |
| `src/std/text/texts.puck` | 0.81 to 0.82 s | 0.82 to 0.83 s | 1.54 s | 1.54 s | 221 to 224 MiB |

Before is slower here than in the table above, 12 s against 7.3 to 7.9 s. The next section says why. A body and a signature gain nothing.

A row whose type no module of the reading made is dropped, since a check looks rows up by the number of a type alone. That nothing makes types
behind the place where the rows are put in was found by a search of the sources, not by a run.

The nine edits from above, one on top of the other: cached and cold say the same, byte for byte and with the same exit code. What each
read is in [taught](edits/taught), with the rows of all runs.

## Why the same edit became slower: summaries that are made anew

2cddcd5b10 against its parent 0a2acf6a18, a comment at the end of `src/std/collections/supplies.puck` in the sources of 03f1dcaa40, all threads,
three runs each: 8.11 to 8.22 s before, 12.11 to 12.37 s after, 698 files read by both. Since that commit a module's functions are walked a second time
where a fact about views came that a walk had asked about. It mends a wrong result, so it is a cost of the check and no slip.

What those walks are, counted by a compiler with counters in it, in a cold check of the compiler's 778 files. The first of two runs:

| | |
|---|---|
| walks in all | 48,693 |
| first walks | 38,184 |
| again in the first pass, where functions call each other | 2,817 |
| **second walks, behind the first pass** | **7,692** |
| of these for a fact that a function of another group added | 5,985 |
| for a fact that another function of the same group added | 1,068 |
| for a fact that the function itself added | 374 |
| for two types that share a bit of `type % 64`, and nothing else | 209 |
| for a callee that says something else now | 56 |
| groups of functions made anew | 5,254 |
| of these that then said something else than before | 373 |

A group with more than one cause counts under the first of: another group's fact, a callee, its own group's, its own, a shared bit. The second run has 250 for
the shared bit in place of 209, and the rest the same: a type has the number of whoever entered it first. So the bits and the own facts are 8 of 100
second walks. The large part is that a fact came later than the walk that asked, and 93 of 100 groups then say what they said before. No summary took
more than two passes. A cold check reads every module twice, so these are the walks of 1,573 summaries. The counters are in no commit.
