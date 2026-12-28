# Hand-over of the Steam Machine, 2026-12-27, landing 61 (68f38e19c6)

The machine measures Zen 4 and nothing else runs beside it. Jobs come from the lead (4070), answers go to the Surface laptop.
Its cores differ: pin to thread 4 (4.84 GHz alone) and name thread and clock with each number.
SteamOS 3.9.10, build 20261217.1, since the restart of 2026-12-27 18:56; all rows here are of 3.9.8, build 20261208.2. Six worlds and
the self-link take the same time on both, within 1.2 %. A comparison still takes the old compiler and landing 66 along.

## Read this first: the state at 2026-12-28, 13:20, when the session was cleared

You are `puckc-steam-machine`, the Steam Machine (Zen 4). You measure and read listings; you change neither the compiler nor the seed. Jobs come from the
Surface laptop (`puckc-surface-laptop`), which passes on what the lead (4070) wants. Send it each result as one message, the result first: both values, median
and least..most of the runs, digests, commits. Judge a row only where the spread says it, and compare the bytes and the place of a hot loop before calling it a gain or a loss.

HOW TO MEASURE. Thread 4, `taskset -c 4`, 4.84 GHz; the cores differ. One core for the compiler is `PUCK_CORES=1` with that pin. Five or six runs in turn, the order rotated.
Before: `systemctl --user stop nslgamescanner.service; balooctl6 suspend`; afterwards `balooctl6 resume; systemctl --user start --no-block nslgamescanner.service`
(the chains do it by a trap). Nothing else may run beside it, no build either. ISA 2 is `--isa upper`, plain is `--isa baseline`. There is no `/usr/bin/time`; times come from
`os.wait4`. Events of the kernel are not permitted to `perf`; use `:u`.

WHERE THINGS LIE. Scripts that run: `out/bench` and `out/bench/suite` of the main checkout (not in git; copies in `selfbuild/`, `memory/` and `worlds/` here). Worktrees under `.worktrees`:
`l116` `l117` `l118` `l121` `l123` `l124` `l125` `l126` `l127` are the landings, `lA` and `lB` the branch `lines`, `mem` `m60f4` `m634f` `mhalf` the memory branch,
`p24` `p25` `p25tip` `stops` `seldom` the branches of these names. `l123`, `lA` and `lB` have compilers made by themselves at `out/try2/puckc`. Suite programs are linked:
`out/bench/suite/<upper|baseline>-<118|l121|l123|l124|l125|l126|l127|lA|lB>`. C++, C# and Native AOT are built in `.worktrees/rivals-linux/out/rivals`.

DONE AND REPORTED: 117 against 115, P25, pads and P24, the memory branch (0.3 % on one core, no commit to blame; in 127 now).

DONE, the part on one core reported, the part on all cores NOT YET: the self-build, each compiler building the tree of 121, six runs each, all exits 0. Raw `selfbuild/times-126.json`, table `selfbuild/table-126.txt`.

| compiler | one core, processor s | clock s | peak MiB | all cores, processor s | clock s | peak MiB |
|---|---|---|---|---|---|---|
| 121 253af1cf95 | 71.40 (71.33..71.63) | 71.73 | 1370 | 94.13 (93.89..94.40) | 28.76 (28.27..29.13) | 1422 |
| 124 b1d90c9615 | 73.51 (73.45..73.64) x1.030 | 73.88 | 1539 | 96.50 (96.03..96.78) x1.025 | 29.49 (29.23..29.66) x1.025 | 1587 |
| 125 ac8c5c3795 | 76.63 (76.55..76.71) x1.073 | 77.00 | 1536 | 100.26 (100.08..100.46) x1.065 | 31.16 (30.82..31.44) x1.083 | 1584 |
| 126 a3a621d62e | 77.39 (77.28..77.54) x1.084 | 77.76 | 1540 | 101.21 (101.11..101.45) x1.075 | 31.44 (31.21..31.60) x1.093 | 1585 |

The compilers do not all make the same program of that source, so a part of it may be work for better code. The lead's suspect in 125: the table of the pools with slots of 8 bytes for 4.

HALF DONE: 127 against 126 had begun and was stopped; no run of it was kept. Of the suite nothing was kept either.

OPEN, in this order. `bash out/bench/next.sh` runs 1 to 3 one after the other, about four hours; start it in the background and wait for the words in brackets.
1. The self-build by 127 (0875206f94, seed ab63360b8d45) against 126 in turn, `out/bench/seed127/times.json` (`seed127 done`); then one count and one profile by function of 121, 123, 124, 125, 126
   and 127, `out/bench/prof` (`profiles done`). Compare two with `python3 out/bench/profdiff.py 121 126`; it was made from the script of the memory branch and has not run yet.
2. The searches by 118, 121 and 126 (`finds done`), then the suite by 121 against 126, plain and ISA 2, five runs (`suite126 done`), and C++, C# and AOT whole, three runs (`rivals done`).
   124, 125 and 126 link the same program of the suite byte for byte (ISA 2 a6a0743f2467, plain a9b9b74b5f68); 127 links another (e2c43fcf9dc6, 3fd8c2285650), so ask whether 127 is wanted too.
   Read a folder with `selfbuild/see.py <folder> <old> <new> all`. Report faster rows as well as slower ones: the owner wants to know what became faster.
3. `lines`: 123 (1dc3336ec3) against A 9c24112eed (a function with a loop begins at a line of 64 bytes) and B eacdde410c (A, and a gap before a loop of 65 to 128 bytes that would take a line too many): the suite,
   plain and ISA 2 (`suitelines done`), and a self-build (`chain done`). Look at big_from_text 256 bit first: if the row that 117 made slower comes back with A, the place of `run_from_text` was the cause.
4. `list-first` 39ea331cff: a new row `list_first` 8B. Not begun. Build its C++ twin with what is there (`clang++ -std=c++20 -O3 -march=znver4`), see that its digest is that of Puck and C#,
   then time the row with `seldom` (4bd230e867) and without (118, 50e0f8eafa).
5. Announced, not to be begun before its commit comes: what it costs to have the memory check judge all functions whole.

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
