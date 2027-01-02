# 0.0.1 on the Steam Deck

Measured on 2027-01-02 on a Steam Deck OLED (Zen 2, ISA 1, 4 cores with 8 threads).
BEFORE is 38e288afaf, MIDDLE 1ed93e58b0 and NOW 3f75d0924e. Each has a worktree and the compiler that it makes of itself.

| Question | Answer |
|---|---|
| 1. Does the compiler make itself? | Yes, byte for byte, at all three commits. |
| 2. What does a player feel? | Nothing. The digests agree, and no frame changes by more than chance. In cycles wolf takes 1.8 % more and the replay of millipede 0.8 %. |
| 3. Why? | The sweep put calls of the library in the place of written formulas, and a call does not know how small its numbers are. The faster compiler has no part in it. |
| 4. What does a check take? | NOW is 10 % faster cold and 14 % faster after an edit, and takes about 410 MiB less. It still needs 3.6 GiB. |

## 1. The compiler makes itself

`bootstrap/seed/puckc seed --make out/gen1`, then `out/gen1/puckc seed --make out/gen2`. `cmp` found the two `puckc` the
same, and their `puckc.exe` have the same SHA-256. `puckc` begins with 3b4ea664b667 for BEFORE, c8f1adf57b65 for MIDDLE
and ec180e405a1d for NOW. These were not timed: a file indexer was running.

## 2. Three worlds

The whole process was pinned to thread 2, with thread 3 left idle. Five runs a side in turns, after one of each that was
declared a warm-up before it began and is in the raw rows as round 1. A frame is 1/60 s. Microseconds a tick, as least,
median and greatest; the slowest tick is the worst of the five runs.

| World | BEFORE | NOW | Share of a frame, NOW | Slowest tick, NOW |
|---|---|---|---|---|
| wolf, 100,000 idle ticks | 44.1, 44.3, 44.6 | 44.6, 44.7, 45.2 | 0.27 % | 0.43 ms, 2.6 % |
| millipede, `coupling.replay`, 2,200 ticks | 236, 313, 315 | 245, 276, 318 | 1.7 % | 2.17 ms, 13 % |
| millipede, 15,000 idle ticks | 273, 278, 279 | 269, 278, 281 | 1.7 % | 2.20 ms, 13 % |
| humblegamingbrick, 1,500 ticks | 4,121, 4,176, 4,186 | 4,010, 4,135, 4,285 | 25 % | 6.12 ms, 37 % |

Every `holds` is the same on both sides and in all runs. The `state` beside it differs between commits; `holds` is the
one that [the list of final states](../../spec/states.txt) says does not hang on the machine code.

- humblegamingbrick and idle millipede: no difference.
- The replay of millipede takes half a second and lands at about 236 or 315 µs on either side, probably by the clock. Its
  time says nothing about the two sides.
- wolf is at the edge of its spread. 14 more pairs of 60,000 ticks had NOW slower in 11, with pairs from 6 % faster to
  8 % slower.

So these two were counted in cycles of user code, 10 runs a side in turns, without what a run of one tick takes:

| A tick | BEFORE | NOW | |
|---|---|---|---|
| wolf, cycles | 158,331 | 161,140 | +1.8 %, no overlap |
| wolf, instructions | 445,881 | 454,510 | +1.9 % |
| millipede by replay, cycles | 801,682 | 808,251 | +0.8 %, 10 of 100 pairs the other way |
| millipede by replay, instructions | 2,133,141 | 2,148,724 | +0.7 % |

That is about 1 µs of a frame for wolf and 2 µs for millipede.

The cartridge was `cpu_instrs.gb` of blargg, from version 7.0 of the collection that the
[trials](../../tests/bricktrials/README.md) name. SHA-256 8c5e12f41e0b; the file is not here. It tests instructions, so
its mix is not that of a game.

## 3. Why wolf and millipede take more

MIDDLE and NOW run the same instructions to within a thousandth of a percent in both worlds (4 runs a side). So it came
between BEFORE and MIDDLE. Profiles name functions that BEFORE does not have as functions of their own:

| World | Function | Share of the ticks | What stood there before |
|---|---|---|---|
| wolf | `Wolf.mixed` | 1.2 % | the same steps inside `Wolf.luck`, which was inlined |
| wolf | `Vectors.magnitude` of three `fixed64` | 1.1 % | `sqrt(off.x * off.x + off.y * off.y + off.z * off.z)` with `off` in -128..=128 |
| millipede | `Vectors.lerp` of two `fixed64` | 1.6 % | `b + (c - b) * part` in `Convoy.spot`, which had 1.0 % itself |

The profiles have about 9,000 and 12,000 samples of the ticks. They point to these functions, and do not prove that
nothing else adds to it.

The two library functions were timed beside the written formulas, each in a caller that knows the ranges
([source](raw/sweptforms.puck.txt), with an `identity` that both give the same). Four seeds each:

| Cycles a call | Written | Library | |
|---|---|---|---|
| length, `v` in -128..=128 | | | no difference could be told, alone or waiting |
| between two points, `t` in 0..=1, calls that do not wait | 24 | 37 | 12.6 more, 1.52 times |
| the same, calls that wait | 26 | 38 | 12.0 more, 1.46 times |

The absolute cycles are those of one more run with seed 1. The differences are those of the four.

- `magnitude` costs nothing more where it is inlined: 17 instructions against 10, in the same time. In wolf it stays a
  call and is made for any `fixed64`. It multiplies and adds in 128 bits, about 40 instructions on its short path.
- `lerp` costs more even where it is inlined: 187 instructions against 132. As a function of its own it has 254. That
  the range of `t` gets lost on the way is my reading and was not traced in the passes.

Possible mends, neither tried:

1. Have the compiler inline such a call, or make a copy of the callee for the ranges of its caller, where these save wide
   arithmetic. This mends the cause for every world. The smallest program for `lerp` is the source above.
2. Write the formula again in the two worlds. This brings back what the sweep took away.

At 1 to 2 µs a frame neither is needed for 0.0.1 by these three worlds.

## 4. A check of the compiler

`puckc check --program puckc --memory --cores 8 --cache-at <folder>`, three rounds with the sides in turns. Cold is an
empty folder. The edit then swaps the two arguments of `min` in `Texts.write`, one line in a body. Least, median,
greatest:

| | MIDDLE | NOW | Medians |
|---|---|---|---|
| cold, seconds | 112.9, 113.0, 125.9 | 101.9, 102.1, 102.6 | -10 % |
| after the edit, seconds | 82.8, 82.9, 83.0 | 70.7, 71.4, 71.4 | -14 % |
| cold, peak by `--memory`, MiB | 4,012, 4,028, 4,050 | 3,597, 3,618, 3,621 | -10 % |
| after the edit, peak by `--memory`, MiB | 3,952, 3,955, 3,967 | 3,517, 3,539, 3,539 | -11 % |
| cold, resident peak, MiB | 4,290, 4,358, 4,365 | 4,015, 4,020, 4,024 | -8 % |

- The 125.9 s was the first run of all. It is kept, and without it the answer is the same.
- An edit of one line in `Texts` still costs 70 % of a cold check, and as much memory. Nearly everything imports `Texts`,
  so this is close to the worst case.
- The peak is in the phase `passes` on both sides. Most of the gain is in what the checker keeps of modules (674 to
  431 MiB) and in the finished bodies of the passes (575 to 370 MiB).
- The Deck has 14.5 GiB, so one such check fits well. Two at once were not tried.
- The sources are not the same: NOW has 2,582 examples and MIDDLE 2,552. NOW does a little more in less time.

What the checks gave up, by their own words: on MIDDLE 33 blocks were not run both ways and 295 only for some inputs; on
NOW 34 and 299. On both, 329 functions were not judged whole for memory. Nothing ran for ISA 2, which this processor does
not have.

## The machine

- On power, battery at 85 % and not charging. Governor `powersave` of `amd-pstate-epp`, preference
  `balance_performance`, graphics limit 15 W. 58 to 64 °C in the ticks, 73 to 77 °C after the checks. Nothing was changed.
- SteamOS with its desktop up: a terminal, the compositor and an agent's program, together some 10 % of one thread.
- **A file indexer spoils measurements here.** `baloo_file` held a thread at 55 to 86 % from the start of the machine and
  had written 461 GB in an hour, while it said that it was idle. `balooctl6 suspend` did not stop it. The owner had it
  disabled before the timings. The round taken while it ran is
  [kept apart](raw/ticks-indexer-running.tsv) and counts for nothing.

## Not run

`puckc states`, the cases, `--platform web`, `--passes`, `--scribble`, the other worlds, a sweep over the library, and
frames in a window.

## Raw rows

[Ticks](raw/ticks.tsv), [pairs of wolf](raw/pairs.tsv), [cycles](raw/cycles.tsv),
[cycles of MIDDLE](raw/cycles-middle.tsv), [checks](raw/checks.tsv), and the profiles of
[wolf before](raw/profile-wolf-before.txt), [wolf now](raw/profile-wolf-now.txt),
[millipede before](raw/profile-millipede-before.txt) and [millipede now](raw/profile-millipede-now.txt).
The commands are in [ticks.sh](raw/ticks.sh.txt), [pairs.sh](raw/pairs.sh.txt), [cycles.sh](raw/cycles.sh.txt),
[cycles-middle.sh](raw/cycles-middle.sh.txt) and [checks.py](raw/checks.py.txt). They repeat and pin commands of `puckc`
and read counters with `perf stat`. `pairs.sh` had a fault of its own and never ran its half for millipede, whose empty rows
are left out.
