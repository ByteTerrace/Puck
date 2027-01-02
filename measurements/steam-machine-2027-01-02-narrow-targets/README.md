# What an edit costs with narrow targets, and the next cause

Steam Machine, Zen 4, Linux, 2027-01-02. BASE is 4e50a47290. Questions 1, 2 and 4 were asked of `narrow-targets` at 42973a462f, question 3 at c4b8235ce8, which has one line more.

1. **After the edit in `Texts` a check takes 23.1 s where it took 42.1 s, and after the edit of the Linux provider 0.67 s where it took 41.8 s.** The leaf costs 6.4 s as
   before. Equal edits from an equal cache differ by 3 percent at most. Edits in a row on one cache do not cost the same: 23.3, then 18.4 and 17.7 s.
2. **All 678 files truly lead to `Texts`.** No module is as broad as the targets were. The next cause is that a stamp has the whole code of each file
   that it reaches: the edit changed the code of blocks in 58 files.
3. **Yes, for both edits.** After a right and after a wrong edit of the provider, the warm check says what the one with an empty cache says, line for line.
4. **`Wolf.tick` calls it, 14 times, and `one.stays` keeps it out**, in the first condition of `goes_in`. Each function that the module of a world exports is a root, and each root
   stays. Without that wolf is 1.5 percent faster.

## 1. The table of edits

`check --program puckc`, all 6 cores, one thread each. Both compilers checked the sources of BASE, in turns, each run from a copy of what its own cold run had
left. Three runs, least, median, greatest:

| The edit, one line in a body | BASE | `narrow-targets` | files to check |
|---|---|---|---|
| `src/std/text/texts.puck` | 41.5, 42.1, 42.4 s | 23.0, 23.1, 23.2 s | 968, now 678 |
| `src/system/linux/processes.puck` | 41.8, 41.8, 42.0 s | 0.66, 0.67, 0.67 s | 968, now 4 |
| `src/puckc/partings.puck` | 6.39, 6.41, 6.42 s | 6.30, 6.31, 6.48 s | 6, now 6 |

The peak after the edit in `Texts` is 2.1 GB and was 4.2. A cold check took 63.8 and 63.1 s, one run each.

### Why equal edits can differ

Three edits of one line each in `Texts`, one after the other on the same cache, by 42973a462f:

| | Time | Runs of blocks known | made anew |
|---|---|---|---|
| first | 23.3 s | 3460 | 2468 |
| second | 18.4 s | 5722 | 206 |
| third, in another function | 17.7 s | 5925 | 3 |

BASE makes 206 runs anew after the same first edit. So 2262 of the 2468 are not of the edit. A run is kept by the code that runs, and that comes out
differently where 678 files are made and not 968. The next edit in `Texts` has the same 678, and finds them. The two stages that run blocks take 6.1 s in the first edit and 1.1 s in the
second, which is the whole difference.

- The 18 and 13 s of the desktop look like a first and a second edit on one cache. I did not see those runs.
- Why the code comes out differently is read and not tried: `goes_in` asks how many calls of a function there are (`one.calls`), and fewer files have
  fewer calls. An edit that reaches another set of files would pay the 5 s again.

### Where the time is now

After the edit in `Texts`, the first on its cache, in seconds of the stages: read 7.7, run the blocks as machine code 4.1, link 3.0, run the blocks 2.0, steps 1.9, passes 1.7, verify 0.6, check
0.6, structs 0.5. The rules of the operators took 12.6 in BASE and are gone.

## 2. Who leads to `Texts`, and the next cause

The graph is the one that the compiler itself uses: a compiler of my own printed `by_code`, `by_tests` and `relied` ([the change](graph/printer.diff)). Of the files that the
command asks for, those that reach `Texts` in it are the 678 that were checked, no more and no fewer.

| | Files |
|---|---|
| checked again | 678 |
| of these name `Texts` in their own code | 298 |
| lead there only through others | 379 |
| have blocks whose code the edit changed | **58** |

(`Texts` itself is the one that is missing in the sum.) The 58 are from BASE, which checks the same files before and after, so there only changed code runs anew: 206 runs.
A file without a block that reaches the edited function is not among them, even if its own code changed.

**The next largest cause is the grain of the stamp, and it accounts for up to 620 of the 678.** `put_all(&m, &v, &p, marks, false)` in `stamp` (`src/compiler/whole/verdicts.puck:422`) puts in the digest
`code` of each file that is reached, which `of_tree` makes of all the bodies of the file (`src/compiler/whole/sourcefacts.puck:198`). So a body that nobody reaches counts as much as one that
everybody calls. A stamp that went by the functions that are reached would spare most of them. 620 is the upper end: the proofs of a file can rest on a body that changes
no code of its blocks.

**No single module is worth cutting first.** What would be spared if a file did not lead to `Texts`, by the same graph:

| Taken away | Spared |
|---|---|
| `Supplies`, every way out of it | 57 |
| `Paths`, every way out | 20 |
| `BigWords`, every way out | 13 |
| the own line to `Texts` of `BigWords`, `Paths`, `Bindings`, `BigIntegers`, `IdLists` and `Supplies`, together | 136 |
| that of all 68 files of the library that have one | 183 |

With the last of these 495 are left, since 155 of the 473 files of the compiler name `Texts` themselves.

## 3. Does the warm check say what an empty cache says?

Yes. c4b8235ce8, `check --program puckc`, the warm one on a cache that was filled before the edit. Compared was all that the command says but the lines `cache:`, and the exit code:

| The edit in `src/system/linux/processes.puck` | empty cache | warm | the same |
|---|---|---|---|
| right: `count > 0` becomes `count >= 1` | exit 0 | exit 0, 0.84 s, 4 files to check | all 7489 lines |
| wrong: the module no longer says `implements Processes` | exit 1 | exit 1, 0.73 s, 5 files to check | all 7492 lines |

The wrong edit is told in another file, and the edited one gets no message: `targets/Linux.puck:9:3: error W012: Linux -> LinuxProcesses does not implement Processes`.

- With the wrong edit undone on the same cache: exit 0, 0 files to check.
- `--cache-verify` after the right edit: exit 0, 968 files checked, and it names no difference.
- **42973a462f tells the wrong edit too**, so this pair does not show the fault that c4b8235ce8 mends.
- **A caller itself cannot be told of much.** I tried nine other edits in a smaller check ([what each said](provider/tried)): a narrower range, another type, a missing function, a cycle, a large frame and others. Another name for the module is
  told at the binding too. Each of the rest was told in the provider or, for the frame, not at all, since a signature has to be that of the contract. So the binding is the nearest to a caller that I found.

## 4. Why `Wolf.mixed` stays a function

In the image that `run` makes, `Wolf.tick` has 14 calls of `mixed` ([the calls](wolf/calls-narrow.txt)). `luck`, which the source has call it, went into `Wolf.tick` and brought them along.

The way to the condition:

1. `imaged` takes the symbols of all that the module exports, `Planfaces.exports`, and gives them to the passes as roots (`src/compiler/whole/worldmaking.puck:1734`). `mixed` is an
   `export`, for `WolfNight`.
2. `works` marks each root: `for symbol in order.roots { ... of.stays = true }` (`src/compiler/passes/polishing.puck:229`).
3. `goes_in` returns `false` at `one.stays` (`src/compiler/passes/rewriting.puck:2557`), before it asks for the size.

That this is the only condition was tried: [a compiler without the line of step 2](wolf/roots.diff) has no call of `mixed` left. Wolf on thread 0, 150,000 ticks, five runs a side in turns, the same
state in all ten:

| | least | median | greatest |
|---|---|---|---|
| 42973a462f | 23,963 ns | 23,979 ns | 24,008 ns |
| without that line | 23,572 ns | 23,608 ns | 23,631 ns |

**That line is no mend as it is.** Its comment says what it is for: the guard of a program for ISA 2 is made for every processor, so what it guards must not go into it. `order.apart` exists for
functions that go into no other, so the guard could ask for that, and a root could then be both a function of its own and a copy in its callers. It touches each exported function of each world. I tried wolf alone, and no program
for ISA 2.

`Vectors.magnitude` and `Bits.each` are still calls without the line, so they have another reason. I did not look for it.

## The machine

- AMD Custom CPU 1772, 6 cores, 15 GB, governor `powersave` with `balance_performance`, as on the page of this morning. No setting was changed for this page.
- The file indexer was not running. The owner had it switched off this morning.
- The timings of questions 1 and 4 ran alone, while I read sources now and then. The checks of question 3 ran two at a time on 3 threads each where they had an empty cache, so their times there are no measurements.
- BASE's compiler is its seed byte for byte. That of 42973a462f is another one than its seed, as it has to be, and was made by the seed in one generation, as asked.

## What was not run

Other worlds, `cases`, `states`, and whether the compiler makes itself. Questions 1 and 2 at c4b8235ce8. The trial of 9ff3b9e8eb in `checktrials`. One thread. The edit of a signature. A wrong edit
on the providers of Windows or the web.

## The raw output

[edits](edits) has the script and the rows, [graph](graph) the counts and how they were made, [provider](provider) how each check ended, and [wolf](wolf) the ticks and the calls. `SCRATCH` is a folder outside of the
checkout and `CHECKOUT` the checkout. The two compilers of my own are in no commit but as the two `.diff` files.
