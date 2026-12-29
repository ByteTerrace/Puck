# Hand-over of the Steam Machine, 2026-12-27, landing 61 (68f38e19c6)

The machine measures Zen 4 and nothing else runs beside it. Jobs come from the lead (4070), answers go to the Surface laptop.
Its cores differ: pin to thread 4 (4.84 GHz alone) and name thread and clock with each number.
SteamOS 3.9.10, build 20261217.1, since the restart of 2026-12-27 18:56; all rows here are of 3.9.8, build 20261208.2. Six worlds and
the self-link take the same time on both, within 1.2 %. A comparison still takes the old compiler and landing 66 along.

## Read this first: the state at 2026-12-29, 11:30, landing 145 (00cfc54544), batch-146 counted

Nothing runs. The checkouts left are `l136`, `l143`, `l144b`, `l146` (ed42e2db2d, compiler f24bc7c0b9ba in `out/two`) and `zen4`.

| what | result |
|---|---|
| worlds, instructions, batch-146 by 145 | none more; ambertide x0.957, wilds x0.970; `holds` the same, also Zen 2 by ISA 2 (`worlds-counted/146.txt`) |

The forms of `loops-that-leave` (origin/vnext-deck 5fe8feb8f9) on 979cc559a2, by 144, ISA 2, thread 4. (e) alone was timed on the loops only.

| what | (e) | (a) with (e) | gap for at most 32 bytes |
|---|---|---|---|
| puckc, second generation | fd8dc65632e1 | 3df6dfbfaf30 | e144f22f4e98 |
| a search that ends in turn 1, always | x1.000 | x0.666 | x1.314 |
| in turn 4, always | x1.000 | x1.334 | x1.176 |
| at up to 64 places | x1.000 | x1.025 | x1.033 |
| `whiles` | x1.000 | x1.001 | x1.083 |
| sort_u64_random 16KiB, 1MiB, 64MiB | not run | x1.016, x1.001, x1.001 | x1.113, x1.037, x1.030 |
| map_find 512, map_miss 32768, map_remove 2M | not run | x0.959, x0.974, x0.986 | x0.971, x1.000, x0.997 |
| court, instructions and time of a tick | x0.996, not run | x0.988, x1.004 | x0.981, x1.003 |
| harbor, instructions and time of a tick | x1.000, not run | x1.002, x0.996 | x0.999, x1.016 |
| wilds, instructions and time of a tick | x1.000, not run | x1.000, x0.998 | x1.000, x0.990 |
| self-build, one core | not run | x1.001 | x0.998 |

No digest moved by any form. Proposed to the lead: (e) yes, the 32 bytes no, (a) a choice.

OPEN, all of it waiting for a word
1. The listing of the end in turn 4 by (a), and of sort_u64_random with the gap for 32 bytes: no cause read.
2. `states` was BAD in the trial landing of 143 for millipede/coupling.replay; whether that is known is asked again.
3. moon by 144, x1.005: no cause found, and no form mends it.
4. The count of landing 146, should it differ from the batch.

## Before that: the state at 2026-12-29, 08:58, landing 145 (00cfc54544)

Cleaned up on the owner's word. Nothing runs. Of the checkouts that the sections below name, only these are left: `l136` (scripts and raw rows in `out/bench`), `l143` (seed of 143, uncommitted; the same as in 6501c575bf), `l144b` and `l145` (the candidates 4f4de6060e and 855bc60a55, whose compilers lie in `out/two`), `zen4` (this branch).
What the removed ones held is in `l136/out/bench/saved`: programs, patches, and what the trial landings of 143 and 144 said.

DONE AND REPORTED since 142

| what | result |
|---|---|
| worlds, instructions, 143 by 142 | none more; harbor x0.232, meadow x0.813, moon x0.966 |
| worlds, instructions, 144 by 143 | court x1.009, moon x1.005; stroll x0.981, gloves x0.983, harbor x0.986, undermoon x0.988, slice x0.990 |
| worlds, instructions, 145 by 144 | none moved |
| court by 144 | the loop of `BroadPhase.run`: 3 nops before it, a jmp behind it, 2,419 entries a tick |
| suite, 144 by 143, ISA 2, six rounds | 56 of 63 rows overlap; find 64MiB x0.980, big_from_text 256bit x0.972; sort_u64_sorted 1MiB x1.013; map_remove 2M x1.002 |
| loops that end early, 144 by 143 | x0.505, x0.506; `whiles` x1.001; an end at the first place x1.007, at up to 64 places x0.670 |
| self-build, 144 by 143 | x0.990 on one core (83.50 s), x0.985 on all (34.40 s) |

## Before that: the state at 2026-12-29, 05:52, landing 142 (c1c6ab66b6)

The relay passed on the owner's word: no more new work. Nothing runs, and nothing here starts again before the owner or the relay says so.

DONE AND REPORTED. Ratios are of time, new by old, unless the row says instructions.

| what | result |
|---|---|
| branch `worlds-counted`, 7277165dce, 142 merged | ready: a landing counts the instructions of a tick of 19 worlds, and 1 percent more is BAD without `--moved <world>=<why>`. Its own check ended with 0. Not run: `--scribble`, a whole landing with it, Windows |
| worlds, instructions, 141 by 140 and 142 by 141 | none has more; `worlds-counted/141.txt` and `142.txt` |
| self-build, 140 by 139 | level: x1.001 and x0.999 |
| `loops-that-leave` 953f67afa6 by 140 | loops that end early x0.501 and x0.502; map_insert 32768 x0.996, 2M x0.993; map_remove 32768 x0.981, 2M x1.011 |
| `match` in a loop, a table from 6 runs on | x0.981 of 139, x0.892 of 140; from 5 runs on x1.020 and x1.027; patches in `match140` |
| `match` with a frequent run, 140 by 139 | the table below |

`match` of 5 to 9 runs with one frequent run, code of ISA 2, three seeds, cycles of 140 by those of 139, geometric mean of the frequent run written first, in the middle and last:

| | 5 | 6 | 7 | 8 | 9 |
|---|---|---|---|---|---|
| in a loop, `if` in front, 80 of 100 | 0.971 | 0.975 | 0.914 | 0.904 | 0.905 |
| in a loop, `if` in front, 95 of 100 | 0.717 | 0.816 | 0.705 | 0.787 | 0.803 |
| in a loop, plain, 80 of 100 | 1.007 | 1.104 | 1.011 | not run | not run |
| in a loop, plain, 95 of 100 | 1.015 | 1.262 | 0.849 | not run | not run |
| outside, `if` in front, 80 of 100 | 1.038 | 0.998 | 0.934 | 0.936 | 0.932 |
| outside, `if` in front, 95 of 100 | 0.947 | 0.883 | 0.808 | 0.757 | 0.783 |
| outside, plain, 80 of 100 | 1.005 | 0.981 | 0.983 | 0.980 | 0.999 |
| outside, plain, 95 of 100 | 1.029 | 1.028 | 1.024 | 1.074 | 1.099 |

The plain means hide the place: written first the frequent run gains, written last it loses, up to x1.710 (in a loop, 6 runs, 95 of 100) and x1.643 (outside, 9 runs, 95 of 100).

WHERE THINGS LIE. Scripts and raw rows are only on this disk, in `out/bench` of the worktree `l136`: `three.py` (instructions of a tick), `job20.sh` with `aheadrows.py`, `ahead-rows.txt` and `m140/` (the table above), `leave2/` with `leave2rows.py` and `leave2maps.py`. Save them before `l136` is removed.
`l137` to `l142` are the landings; `l142` holds the seed of the candidate 3c76bed286 uncommitted, never to be committed. `lleave` and `lleave2` are the two states of `loops-that-leave`, `l140t5` and `l140t6` the two throwaway compilers of `match140`.

OPEN, all of it waiting for a word
1. `loops-that-leave` 5e4bac3c81, the trap behind the function: neither clocked nor read. Then the suite and the self-build by it.
2. list_append and the self-build on `rare-calls-behind` 34a78c1e8c.
3. The count of each candidate `origin/landing-<N>` against the landing before, by the second generation of its compiler (`puckc seed`).
4. The free hunt: map_find 512, map_remove 2M, the thresholds of the compiler that say that nothing has measured them.

## Before that: the state at 2026-12-29, 00:40, landing 137 (2f45a4ec5d)

How to measure stands in the section below. `puckc` from 136 on refuses a `PUCK_*` variable that it does not know: put `env -u PUCK_LLVM_BIN -u PUCK_DXC_BIN` in front.
Scripts that run now lie in `out/bench` of the worktree `l136`. This branch is the worktree `zen4` (local branch `zen4-136`), pushed to `vnext-steam-machine`.
`l136` and `l137` are the landings. `l134a` is 134 with `frequent134/first-then-table.patch`, uncommitted on purpose and never to be merged, like `l134s` and `l134t`.
Many worktrees that the section below names are gone; `git worktree list` says which there are. Their small logs are in `out/bench/saved` of the main checkout.

DONE AND REPORTED. Ratios are of time, new by old.

| what | result | raw |
|---|---|---|
| self-build, 137 by 136 | x0.892 on one core (79.83 s), x0.864 on all (32.31 s); the compiler alone x0.932 and x0.889 | `selfbuild/times-137.json` |
| self-build, 136 by 134 | x0.967 on one core, x0.977 on all | `selfbuild/times-136.json` |
| suite, 136 by 134, three rounds | x1.003 ISA 2, x0.997 plain; list_append 16KiB x1.139 | `worlds/suite-8bd7b39baa.json` |
| list_append | since 136 the call that grows the list lies in the loop: `is_rare` in native/isel.puck does not see what rewriting.puck kept as a call. 137 has it too | `listings/list-append-upper-*.s` |
| wilds, 136 and 137 by 134 | x1.012 and x1.013, waits in the back end, no function found | `worlds/wilds-counters-134-136-137.json` |
| `match` with a frequent arm, 5 to 9 runs | asked first with the rest as written is as good as any, or better, but for 9 runs in a loop at 95 of 100 | `frequent134/ahead/` |
| `match` of 10, 12 and 16 runs, arms with calls | a table in a loop, and outside one from 12 on | `frequent134/calls/` |
| a loop that can end early | x1.51 of Clang's cycles: the end is held as a truth, and the way on is a taken jump | `early-end/` |
| what testing takes, 136 | `states` 1430 s, the cases for the web 302 s | `worlds/validation-steps-8bd7b39baa.json` |

list_sum 16KiB as code of ISA 2 did not get faster when its pad came back in 136, so the pad is not the cause of its x1.13.

OPEN
1. A throwaway compiler of 137 that lays the growth of list_append behind, to clock it: not to be built before the lead says yes.
2. A branch that makes the tests faster, when there is one to time. It goes ahead of all else.
3. `total` of counts-held-in-loops again, when the commit of the mend is named.
4. The free hunt: map_insert (its loop keeps the table and the hash in the frame since 136), map_find 512, list_sum of ISA 2 against plain, the thresholds of the compiler that say that nothing has measured them.

## The day before: the state at 2026-12-28, 20:25, landing 134 (b404bd2c90)

You are `puckc-steam-machine`, the Steam Machine (Zen 4). You measure and read listings; you change neither the compiler nor the seed. Jobs come from the
Surface laptop (`puckc-surface-laptop`), which passes on what the lead (4070) wants. Send it each result as one message, the result first: both values, median
and least..most of the runs, digests, commits. Judge a row only where the spread says it, and compare the bytes and the place of a hot loop before calling it a gain or a loss.

HOW TO MEASURE. Thread 4, `taskset -c 4`, 4.84 GHz; the cores differ. One core for the compiler is `--cores 1` behind the command with that pin; from 133 on `PUCK_CORES` is not read, and nothing says so. Five or six runs in turn, the order rotated.
Before: `systemctl --user stop nslgamescanner.service; balooctl6 suspend`; afterwards `balooctl6 resume; systemctl --user start --no-block nslgamescanner.service`
(the chains do it by a trap). Nothing else may run beside it, no build either. ISA 2 is `--isa upper`, plain is `--isa baseline`. There is no `/usr/bin/time`; times come from
`os.wait4`. Events of the kernel are not permitted to `perf`; use `:u`.

WHERE THINGS LIE. Scripts that run: `out/bench` and `out/bench/suite` of the main checkout (not in git; copies in `selfbuild/`, `memory/` and `worlds/` here). Worktrees under `.worktrees`:
`l116` `l117` `l118` `l121` `l123` `l124` `l125` `l126` `l127` are the landings, `lA` and `lB` the branch `lines`, `mem` `m60f4` `m634f` `mhalf` the memory branch,
`p24` `p25` `p25tip` `stops` `seldom` the branches of these names. `l123`, `lA` and `lB` have compilers made by themselves at `out/try2/puckc`. Suite programs are linked:
`out/bench/suite/<upper|baseline>-<118|l121|l123|l124|l125|l126|l127|lA|lB>`. C++, C# and Native AOT are built in `.worktrees/rivals-linux/out/rivals`.

DONE AND REPORTED: 117 against 115, P25, pads and P24, the memory branch (0.3 % on one core, no commit to blame; in 127 now).

DONE: the self-build, each compiler building the tree of 121, six runs each, all exits 0. Raw `selfbuild/times-126.json`, table `selfbuild/table-126.txt`.

| compiler | one core, processor s | clock s | peak MiB | all cores, processor s | clock s | peak MiB |
|---|---|---|---|---|---|---|
| 121 253af1cf95 | 71.40 (71.33..71.63) | 71.73 | 1370 | 94.13 (93.89..94.40) | 28.76 (28.27..29.13) | 1422 |
| 124 b1d90c9615 | 73.51 (73.45..73.64) x1.030 | 73.88 | 1539 | 96.50 (96.03..96.78) x1.025 | 29.49 (29.23..29.66) x1.025 | 1587 |
| 125 ac8c5c3795 | 76.63 (76.55..76.71) x1.073 | 77.00 | 1536 | 100.26 (100.08..100.46) x1.065 | 31.16 (30.82..31.44) x1.083 | 1584 |
| 126 a3a621d62e | 77.39 (77.28..77.54) x1.084 | 77.76 | 1540 | 101.21 (101.11..101.45) x1.075 | 31.44 (31.21..31.60) x1.093 | 1585 |

The compilers do not all make the same program of that source, so a part of it may be work for better code. The lead's suspect in 125: the table of the pools with slots of 8 bytes for 4.

127 takes the same time as 126 and x0.68 of its memory.

OPEN
1. `total` of counts-held-in-loops again, when the Surface laptop sends the commit of the mend.
2. What it costs to have the memory check judge all functions whole. Not to be begun before its commit is announced.
3. Offered, not asked for yet: a profile by function of the self-build by 133, by the sources of 134 built by 133, and by 134.
4. `Pairing` (two turns in one) does not fire in a linked program. The lead has it. No time was taken of it.
5. In Maps.place_of a register goes to the stack and back twice in the loop, only to have a zero. Reported, its cost not measured.

DONE AND REPORTED on this day. Ratios are of time, new by old. In the suite's files the third word is the least of a run, and a row is the median of the runs' leasts.

| what | result | raw |
|---|---|---|
| self-build, 129 by 128 | even; the suite of 127, 128 and 129 is the same program | `selfbuild/times-129.json` |
| self-build, 134 by 133, tree of 134 | A LOSS: x1.117 pinned to one thread, x1.167 on all cores (33.04 -> 38.57 s). The sources of 134 built by 133: x1.078 and x1.147 | `selfbuild/times-134.json` |
| suite, 134 by 133 | x0.950 ISA 2, x0.947 plain; map_miss 32768 x1.16, with more jumps guessed wrong and the same instructions | `worlds/suite-b404bd2c90.json` |
| worlds, 134 by 133 | wilds x0.963, ambertide x0.980 on all cores; x0.956, x0.974 on one | `worlds/back-b404bd2c90.json` |
| worlds, 129, 131, 133 | 133 even with 129; 131 x1.78 and x1.55 | `worlds/back-80362caa87.json` |
| `match`, three forms, 4 to 12 runs | in a loop a table is the best from 4 runs on, or within 2 % of it, but for 6 runs drawn; outside a loop the written order is the best for drawn numbers; halving loses to the written order for drawn numbers everywhere | `new134/measured.json` |
| `total` of counts-held-in-loops | no gain at 492 bytes, and x0.16 with a gap behind the row: the question in front reaches 4 bytes too far | the same |
| `lines` A and B by 123 | self-build even; list_append 16KiB x1.21, the same bytes in a worse place | `worlds/suite-b404bd2c90.json` |
| `list-first` 39ea331cff | list_first 8B: seldom x1.041 by 118, and list_append 16KiB x0.857. The digest of C++ agrees | the same |
| list_sum 16KiB, ISA 2 | x1.13 since landing 124, cause not shown | the same |

Further worktrees: `l128` `l129` `l131` `l133` `l134` are landings. `lfirst` is 39ea331cff with its C++, C# and AOT under `out/rivals`. `l134t` and `l134s` are 134 with the two patches of `new134/`, uncommitted on purpose
and never to be merged, with their compilers at `out/try/puckc`. 128 and later refuse the trees of 121 to 127, and 134 refuses that of 133, so a self-build of two landings takes the newer tree.

TRAPS. millipede has two speeds, and no ratio of it counts. map_miss and map_find 32768 follow the guesses of jumps. The C# list rows change with what ran before them. Compare the worlds of two landings by `holds`, never by `state`.
`worlds/phases.py <rows> <programs>` shows the counters of each size of a row. `selfbuild/see3.py <folder> <old> <new> <rivals folder>` reads a suite. Report faster rows as well as slower ones: the owner wants to know what became faster.

## The 18 worlds, the "before" for the lane pass and the short ways of division and root
- `worlds/rows-68f38e19c6.json`: `old` and `new` on the sources of ae5c37cc75, `own` is landing 61 on its own sources. Ten runs
  of each in turn; `old0`, `new0` and `own0` are runs of 60 ticks, for the start. An instant takes 1.27 times the old one's time
  (geometric mean of the ratios of medians), the worlds' own ticks 1.54, the node 0.60.
- `worlds/rows-83f65f09a1.json`: `old`, `new` (landing 61) and `own` (landing 66) in one series, all on the sources of ae5c37cc75:
  1.26 and 1.25 for an instant. In this file alone `own` is another compiler and not other sources.
- `worlds/rows-9bbee579ce.json`, on 3.9.10: `old`, `new` (landing 66) and `own` (landing 71) in one series, all on the sources of
  ae5c37cc75: 1.251 and 1.084 for an instant, 1.509 and 1.298 for the own tick. Landing 71 takes 0.867 of the time of 66.
- `worlds/rows-ccbc769728.json`, on 3.9.10: `old`, `new` (landing 71) and `own` (landing 77): 1.084 and 1.029 for an instant. Landing 77 takes
  0.949 of the time of 71, by `wilds` and `ambertide`, which take 0.64; the other 16 lie between 0.97 and 1.03.
- `worlds/rows-40b953c9f3.json`, on 3.9.10: `old`, `new` (landing 77) and `own` (landing 80): 1.027 and 0.977 for an instant. Landing 80 takes
  0.951 of the time of 77, `moonbreaker` 0.71, `court` 0.87, `undermoon` and `pinball` 0.90. None is slower beyond its spread.
- `worlds/rows-3ab9eca5fa.json`, on 3.9.10: `old`, `new` (landing 80) and `own` (landing 87): 0.977 and 0.978 for an instant. Landing 87 is
  as fast as 80, with the same number of instructions in each world.
- `worlds/rows-ed921d6909.json`: `old`, `new` (landing 93) and `own` (landing 94) on one core, five runs. `worlds/split-ed921d6909.json`: the
  eight worlds with loops that 94 splits, on the sources of 94, on all cores and on one.
- `worlds/wake8-9fd2a7c8c4.json` and `worlds/wake8-loops-9fd2a7c8c4.txt`: `worth_waking` 8 for 4 on landing 100. It does not land: flat out wilds
  takes 1.05 and meadow 1.19 of the time, and on the clock nothing gains. For runs on the clock with a count of ticks, `turn` in
  `src/node/scheduler.puck` has to wait although `ticks` is not 0 (`if node.stepped != 0 { return 0 }`), which is not on any branch.
- `worlds/ranges1024-9fd2a7c8c4.json` and `worlds/ranges1024-loops-9fd2a7c8c4.txt`: `ranges` 1024 for 64 on landing 100. No world is slower beyond
  its spread, and cells takes 0.50 of the time flat out and 0.77 on the clock. The second file also has wilds with the calling thread held to
  one core, which changes nothing.
- `worlds/back-350ad83873.json`: landing 115 against 114 and 107, six worlds. As code of ISA 2 wilds on one core is 0.949 of 114, as code of ISA 1
  pinball, wilds and ambertide are 0.953 to 0.958. No world is slower beyond its spread.
- `worlds/suite-350ad83873.json`: tests/rivals by landings 107, 113, 114 and 115 for both ISAs. The table made of it is on `rivals-linux`.
- `worlds/suite-d52f7824a3.json`, `worlds/back-d52f7824a3.json`: landing 117 against 115, the suite and eight worlds for both ISAs, by `worlds/back.py`. map_miss of 512 takes
  0.93 to 0.96 of the time and map_find of 32768 0.87 to 0.96; list_append of 16KiB takes 1.08 to 1.11, with the loop of `Bytes.copy` without its pad. No world moves beyond its spread.
- `worlds/divide-333aff54bc.json`: P25 (333aff54bc, `borrows` with landing 118) against landing 117, the rows of the big integers, C++ beside big_divide, and the loop of
  `BigIntegers.divide` at eight places of a line by `worlds/divplaces.py`. big_divide of 4096 and 16384 bits takes 0.58 to 0.62 of the time, at each place 0.60 to 0.64.
- `memory/`: `puckc seed --make` of the tree of landing 116 by the compiler of 116 (A) and by that of f3891679da (B, `memory`), six runs each in turn by `memrun.py`, on thread 4
  and on all cores. B takes 1.004 and 1.007 of the processor time and 0.64 and 0.68 of the memory. 116 prints no table for `PUCK_MEMORY=1`.
- `worlds/append-4bd230e867.json`: `stops` (ff6c971787), P24 (8270da6812) and both (4bd230e867) against landing 118: the suite, eleven worlds, and `run_append` at sixteen places of a line
  by `worlds/appendplaces.py`. list_append of 16KiB takes 0.90 to 0.94, 0.93 to 0.95 and 0.84 to 0.86 of the time. The loop without P24 is 21 % slower at two places, that of P24 at none.
- `memory/times-634f75350a.json`: 116, f3891679da, 60f4fe2727 and 634f75350a, six runs each in turn by `memrun2.py`: on one core 1.003 of the processor time for all three, on all cores
  1.004 to 1.006 within the spread. `memory/walk-634f75350a.json`: fourteen commits on the way by the counters, by `memhalf.py`: the same number of instructions within 0.05 % at each,
  and no commit with a step beyond what one program differs from itself (0.3 % of the cycles).
- `worlds/loopheads.py`: the heads of short loops, told from other labels that a jump goes back to by following the jumps. A return or a `ud1` between
  a head and its jump back does not say that there is no loop: a stop in a loop is jumped over.
- `worlds/place.py`: which functions of two linked programs differ in their code, their pads and their place in a line, and which short loops cross
  one. The loop of `run_pop` has 14 bytes: at the 13 offsets where it crosses a line of 64 a turn takes two cycles, at all others about one.
- `worlds/back-4d1d70047d.json`: landing 107 against 100, and ambertide on one core against 93. cells on all cores takes 0.571, and no world is slower
  beyond its spread. ambertide on one core is 1.032 of 93. millipede has two speeds 10 % apart, and a run gets one or the other.
- `worlds/suite-4d1d70047d.json`: tests/rivals by landings 94 and 104 whole, both ISAs, with C++ and C# beside the big integers and the sorts; `list_*`
  by 94, 104 and 107, and `sort_u64_*` by 104 and 107. The table made of it is on `rivals-linux`. A row can move by 11 % with where its code lies:
  `list_append` 16KiB did, with the same instructions.
- `worlds/back-9fd2a7c8c4.json`: landings 93, 99 and 100. With 100 cells is as fast as with 93 again.
- `worlds/loops-ed921d6909.txt`: each loop that 94 splits and that a run reached, whole and split, with ticks flat out and on the clock.
  `worlds/loops.py` and `worlds/looptimes.py` time them by breakpoints on the call of `split`. The estimate is 1.3 to 6 times what a loop
  takes here, and more where most turns end early.
- To compare the code of worlds, compare the objects that `puckc run` stores (`out/bench/runcode.py`). `puckc build` leaves the passes out,
  so its objects are alike even where the code that runs differs.
- Landing 89 (47b68f915b) was not timed: `puckc run` by 87 and by 89 stores the same images for each of the 18 worlds, so
  the own ticks of 87 are its own ticks. The program of the suite in `rivals/` is that of landing 80 but for one byte, the limit of a loop.
- `worlds/cores-ed921d6909.json`: wilds and ambertide by `old`, `l93` and `l94`, on all cores and on one, ten runs. Landing 94 takes 0.64 and
  0.63 of the time of 93 on all cores, and 1.64 and 1.10 of the old compiler's.
- `worlds/limit-bce711d3da.json`: `check` of the compiler with a work limit of 40,000 against 6,000. The limit stays at 6,000.
- `worlds/cores-c0c9575683.json` and `cores-ccbc769728.json`: `wilds` and `ambertide` on all cores and on one, by the old compiler and by landings
  72 and 77. `worlds/cores.py` makes them.
- `worlds/rows-ae5c37cc75.json`: the same for the compiler of ae5c37cc75, made by itself with `--polish`: 1.37, 1.58, 0.83.
- `worlds/worlds.py` makes the runs, in about 12 minutes. It wants the worktrees `.worktrees/cmp-ae5c` (ae5c37cc75, whose
  `bootstrap/seed/puckc-tools` is the old compiler, sha256 cc5df420) and `.worktrees/l61` (68f38e19c6), both detached.
  For another compiler change `P`, and `C`, the folder that it writes to: it writes over rows.json there.
- Before it: `systemctl --user stop nslgamescanner.service; balooctl6 suspend`. After it: `start` and `resume`.
- Noise, ten runs: self-link on thread 4 0.4 %, an instant mostly under 3 %. shoal's own tick jumps by 17 % in one run of five.

## ARM64 at 68f38e19c6
- Cases 617 right, 62 bare; library 178 right, 3 bare; the same with the passes.

## ARM64 at 83f65f09a1, by `puckc check --each --arm64`
- 694 of 695 cases and 181 of the library ran, all right, the same with the passes. `cases/rules.puck` is refused before it runs.

## ARM64 at 9bbee579ce (landing 71)
- The 700 files of `cases/*.puck` and the 182 of the library, without and with the passes: all that ran in the emulator is right.
  `rules.puck` is refused before it runs, and `secrets-of-other-images.puck` fails at its `build`, both as at 66.
- `check --each cases`, with the folders below it, names 625 of 2,151 programs, 589 of them in `cases/refused`. It names the same 625
  without `--arm64`.

## ARM64 at 40b953c9f3 (landing 80)
- The 730 files of `cases/*.puck` and the 182 of the library, without and with the passes: all that ran in the emulator is right.
  `secrets-of-other-images.puck` still fails at its `build`. `rules.puck` passes now.

## Puck, C++ and C#: `rivals/`
- The raw output of the three runs, thread 4 at 4.84 GHz, of the programs of cecb1a389e. `order.txt` has the times at which each
  began, and `clock.txt` the clock every 2 s. The table is in `tests/rivals/README.md` on `rivals-linux`. Puck was linked there by
  landing 70, whose `link` left out the passes.
- `landing-75/`: three runs of Puck alone, the same sources linked by 3efd4aa8eb, with the passes.
- `landing-77/`: the same by ccbc769728, whose loops run in lanes. `landing-80/`: the same by 40b953c9f3.
- `perf/`: instructions and cycles of four rows. `perf.txt` has Puck of landing 70 and C++, `perf-75.txt` and `perf-77.txt` Puck of landings
  75 and 77. `perf-rivals.py` says how the start is left out. `clock-rows*.txt` have the rows with `--clock`, of 63a14f2bef.

# Before that, at landing 56 (77ddf0e10c)

## What the machine is
- Zen 4, 6 cores with 12 threads, AVX-512 and SHA-NI, 15 GiB, Linux. It measures Zen 4, and runs drawn programs, `wide` and ARM64.
- Branch `vnext-steam-machine`, worktree `.worktrees/check-4070` (local branch `check-4070`). The main checkout has the same branch at 0acd6d313a, 388 commits behind; it is the owner's and was not touched.
- The 2060 is retasked by the owner: no work goes there until the owner says so.

## What ran last, at 77ddf0e10c
- `count.sh link`: `make` and `puckc` link.
- The seed, in a clean checkout, 39 s: puckc a9d84189 and puckc.exe b56ba032, as committed. It leaves puckc.exe with the mode 100755, which git shows as a change.
- t18 and t3188 (`scripts/`): right on x64 and wide, without and with --polish.
- `states` by the new `puckc`, stopped at 590 s: all 116 plays right (29 worlds, four forms), the replays not done. The one replay that it named, slice/strokes as WebAssembly, had just been cut off; `states slice` alone is right.

## Before that
- 6,000 drawn `turns` (seeds 9301 to 9304) at dce229c710, x64 and wide: none wrong.
- ARM64 (emulator) and wide at 2272a31bfe: cases 581 right, 44 bare; library 176 right, 3 bare, 1 refused.
- Comparison at ae5c37cc75, Zen 4. Self-link, 1 thread: yesterday's 13.1 s, 383 MB; new 18.0 s, 1,284 MB. 12 threads: 4.9 s, 7.7 s.
  Own code of a world, ns: stroll 2828, new 2005; shoal 52, 64; cells 37541, 40960. Node: 1870, 1371; 912, 671; 2049, 1596.

## Not run at 77ddf0e10c
- Cases, library, trials, drawn programs, ARM64, wide, any time.

## Where things lie
- Drawn programs: `out/drawn` of this worktree: `t4` (seeds 8101, 8102), `t5` (9301 to 9304), `bel`, all kinds with seed 6053. The drawer is `tools/fuzz`.
- `probes/` beside this page: small programs from the day, most of them variants of faults that are mended. `reduced` and `drawn` hold what was cut down.
- ARM64: `D=~/.local/share/puck-arm64; ARM_RUN="$D/qemu-aarch64 -L $D/root" sh tools/counts/count.sh arm 7`. An emulator, no real chip.

## Traps
- `timeout` around `states` makes the replay that it cuts off look wrong.
- `xargs` under `timeout` ends without a word on what was not reached: count it.
- Worlds without `--seed` differ from run to run. Nothing else may run while times are taken.
