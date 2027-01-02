# 0.0.1 on the Steam Machine: is it sound, what an edit costs, and wolf

2027-01-02, Zen 4, Linux. The commits: BEFORE 38e288afaf, MIDDLE 1ed93e58b0, NOW 3f75d0924e. Each was in a worktree of its own with the compiler that it
makes of itself (`seed --make`, second generation).

1. **NOW is sound on Linux** as far as five commands ask. Nothing failed.
2. **After a body edit NOW takes 41.2 s where MIDDLE took 49.0 s**, 16 percent less. But such an edit in `Texts` still checks all 968 files
   again, because every verdict hangs on all that the targets bind. That is the thing to mend next.
3. **Wolf is 2.2 percent slower in NOW than in BEFORE.** Three short pieces of code that stood in a line are calls now.

## 1. Is NOW sound on Linux?

Yes. Each command ran once, with an empty cache.

| Command | Ended with | What it said |
|---|---|---|
| `seed --make`, three generations | 0 | all three are the seed byte for byte, for Linux and for Windows ([sums](sound/sums.txt)) |
| `check --each cases` | 0 | none of 2932 programs said or did otherwise than it should |
| `states` | 0 | all 37 worlds end as `spec/states.txt` says, in all four ways |
| systemtrials | 0 | 192 held, 0 did not |
| `check --program host-linux` | 0 | no check failed |

MIDDLE's generations are its seed too. BEFORE's second generation is its first, and not its seed, which is older than its sources.

What gave up, as the commands said it. I did not ask whether each was there before NOW:

- `cases`: 29 programs have functions that were not judged whole for memory, 22 have blocks that were not run both ways, 46 have blocks that ran both
  ways for some inputs only. 31 are wishes.
- `host-linux`: 2 functions were not judged whole for memory. 20 blocks were not run both ways (18 in run 6, which had 1295 examples and not 1531),
  and 210 ran both ways for some inputs only.

Not asked: the rest of run 6, which is the web, the programs, the pages, `compose` and the other trials. The times in `sound/` are no measurements, since
the file indexer of the desktop took most of a core meanwhile.

## 2. What does an edit cost?

`check --program puckc` with all 6 cores (`puckc` takes one thread for each). Both compilers checked the same sources, those of NOW, in turns. The edit is `body` of
2026-12-30: `end > 0` becomes `end >= 1` in `Texts.trimmed_end_where`. Each run after the edit began with a copy of what a cold run of its
own compiler had left. Three runs each, least, median, greatest:

| | MIDDLE | NOW | less, by the medians | peak |
|---|---|---|---|---|
| cold | 70.5, 70.6, 71.0 s | 61.7, 61.9, 62.9 s | 12 % | 4.6 to 4.2 GB |
| after the edit | 48.5, 49.0, 49.1 s | 41.0, 41.2, 41.6 s | 16 % | 4.5 to 4.1 GB |

Which stage gained I do not know: MIDDLE was not traced.

### Why one line costs two thirds of a cold check

One run each of NOW with `--cache-report`, each from the same filled cache:

| What changed | Time | Files to check | Runs of blocks made anew |
|---|---|---|---|
| nothing | 0.47 s | 0 of 968 | |
| a comment in `Texts` | 1.05 s | 1 | 372 |
| a body in `src/puckc/partings.puck` | 6.2 s | 6 | 57 |
| a body in `Texts` | 41.5 s | **968** | 206 |
| a body in `src/system/linux/processes.puck` | 41.6 s | **968** | **0** |

MIDDLE also has 968 to check after the edit in `Texts`, so the faster compiler did not bring it. On 2026-12-30 it was 635 of 750.

The stamp of a verdict has the code of all that its source leads to, and of what `Book.relied` holds. Since 9ff3b9e8eb each source that
`configures` is in there (`src/compiler/whole/verdicts.puck:623`), which is each target and each program with a `bind`. `reach` then follows these like any
other. `targets/Linux.puck` binds `Processes = LinuxProcesses`, and that calls `Texts`. So `Views`, which names no module at all, is checked again when
`Texts` changes. The last two rows of the table were said beforehand from this reading and came out so. I did not build a compiler without it.

The smallest program, by the same reading and not run: an interface `Disk`, a module `D implements Disk` whose body calls `T.f`, a target with `bind Disk = D`, and a
module `Alone` that names nothing. Check it, change the body of `T.f`, and check again with `--cache-report`: `Alone` is to be checked.

### What is made again

The stages of the traced run, 41.5 s ([all of them](edit/trace-stages.txt)):

| Stage | Seconds | What is in it |
|---|---|---|
| rules | 12.4 | 125 rules of `OperatorRules` proved again, none kept. Two of them take 9.9 and 8.9 s on one thread each |
| read | 8.7 | 1582 summaries of memory (17.9 s of all threads together) and 29,016 proofs (6.5 s), none kept |
| passes | 7.9 | 38,091 pieces, none kept. The six threads work 1.7 s each in it, and the rest is on one thread |
| link, twice | 4.5 | the code of 45,097 functions, none kept |
| steps, verify, structs | 5.0 | none kept |
| run the blocks, both ways | 1.6 | 11,650 runs known, 206 made |
| check | 0.7 | 861 of 4512 pieces say that they were kept |

### What to keep next, in this order

1. **Let a verdict hang on what a target binds only where its source leads to that contract.** A target would count for everybody by its
   own text, which has the bindings, and a provider behind its interface, as one that `implements` it does already. An edit of a provider would then leave alone
   whoever does not reach the contract. `OperatorRules` names no module, so by the same reading the 12.4 s would go after the edit in `Texts` too. Many files do lead to `Texts`, so do not expect
   the 6 s of `Partings` there. The trial that came with 9ff3b9e8eb has to go on holding: a caller is checked again when its binding changes.
2. **Keep the proof of each operator rule**, by its text, the choice of types and the code of the prover, as the lines with `=>` are kept (274 known, 0
   decided anew in the same run). That also saves the stage in a cold check by a new `puckc` with the same prover. No number of threads makes the stage
   shorter than its longest rule.
3. **Take the steps and the code of functions that did not change.** Steps, verify, passes, structs and link are 17.4 s, and they are made to know the key of each run
   of a block. They led to 206 runs here and to none after the edit of the provider. `link` and `build` keep these things by function already, and `check` takes none
   of them (`src/puckc/README.md`, "What a save does again").
4. **Keep the summaries of memory**, as the page of 2026-12-30 said. They are the largest part of `read`.

What each would save together with the others was not measured. The seconds are those of the stages in one run.

## 3. Wolf, BEFORE against NOW

NOW is slower: 24,103 ns a tick against 23,590, 2.2 percent. `puckc run worlds/wolf --headless --fresh --ticks 209986 --seed 7 --cores 1` on thread 0, a fast
core, its other thread left alone, five runs a side in turns:

| | least | median | greatest |
|---|---|---|---|
| BEFORE | 23,572 ns | 23,590 ns | 23,684 ns |
| NOW | 24,057 ns | 24,103 ns | 24,139 ns |

All ten hold the same state at the end (`324069f2...`), and at tick 36,000 both hold what `spec/states.txt` says.

Where it went, by profiles of 1,200,000 ticks (29,108 and 29,940 samples). ns are the share times the tick. Chance alone moves the two
large rows by about 100 ns:

| | BEFORE | NOW |
|---|---|---|
| `Howls.tick` | 11,430 | 11,270 |
| `Wolf.tick` and `Wolf.unit` | 9,540 | 9,290 |
| `Vectors.magnitude'f35` | in the line | 340 |
| `Wolf.mixed` | in the line | 260 |
| `Headings.from_angle` | 1,680 | 1,660 |
| `Scheduler.turn` | 90 | 190 |
| `Bits.each'8abf...` | in the line | 140 |

So about 350 ns are of Wolf's rules and 240 of the scheduler. The instructions of the three are in [wolf/code](wolf/code):

- **`Wolf.mixed`** is 26 bytes and stays a call. It was two lines of `luck` before.
- **`Vectors.magnitude`** is there as the version for any vector, 243 bytes, which adds its squares in 128 bits. Wolf clamps the vector to -128 to 128
  in the line before, which the old `sqrt` in the line could use.
- **`Bits.each`** with the block of `Scheduler.turn` is a function of 946 bytes with a frame of its own, and takes part of what the block uses over the stack. One world
  runs, so all of that is for one bit.

**The functions of the library are not slow.** In [a program of their own](wolf/sweptwolf.puck), where the compiler puts them into the line, four runs with the seeds 1 to
4 give for calls that wait:

| | as it was | by the library |
|---|---|---|
| length of a short vector | 38.6 to 38.7 cycles, 39 bytes | 39.5 cycles, 57 bytes |
| walk over one set bit | 3.5 to 3.6 cycles | 3.1 to 3.2 cycles |

Both differences are under the 0.9 cycles that `measure` calls too little. So the mend belongs into what decides whether a call goes into the
line, or whether a version is made for the range of an argument, and not into the library or into Wolf. Why these three stayed calls I did not look into, nor what each
costs when it alone is put back. With more worlds awake the scheduler's part is another one.

## The machine

- AMD Custom CPU 1772, 6 cores, 15 GB. Governor `powersave` with `balance_performance`, boost on, nothing changed. I did not find the power limit of the processor.
- 68 to 69 degrees before and after each cold run but the first, which began at 46. 63 to 64 around those after the edit, but for the first, which began at 68.
- The desktop was up, with a terminal and an agent that waited. Nothing else ran.
- The file indexer (`baloo_file`) took most of a core at first. The owner had it switched off before the timings. Two cold runs from before that, 83.8 s for MIDDLE and 75.9 s for
  NOW, [do not count](edit/rows-with-indexer.txt). A third was ended.

## What was not run

MIDDLE with `--trace`. Any edit with one thread, and the edit of a signature. The library as a whole, the slow cores, other worlds, the rivals. Any replay of wolf: it has none, so
this is an idle world whose shepherd fights alone.

## How to repeat it

[sound.sh](sound.sh), [edit.sh](edit.sh) and [wolf.sh](wolf.sh) have the commands, and [one.sh](one.sh) runs each of them and takes its time and peak from systemd, since `puckc`
has nothing that repeats a command and tells its peak. `SCRATCH` stands for a folder outside of the checkout. The raw output stands in [sound](sound), [edit](edit) and [wolf](wolf),
cut down to the lines that say how a command ended and what its cache did. The trace has 26 MB and was left out.
