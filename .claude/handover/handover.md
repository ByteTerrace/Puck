# Hand-over of the Deck, 2026-12-28 20:15, at landing 134

## Read this first

WHO: you are the session `puckc-steam-deck` on KITT-DECK, the Steam Deck: Zen 2, 4 cores, 8 threads, 14 GB, no AVX-512. You measure and do
nothing else: no compiler is written here and no seed is made to commit. No Clang, nothing installed (the owner's word), so there is
no C++ and no Native AOT on Zen 2. Jobs come from `puckc-surface-laptop`, the relay of the lead (`puckc-desktop-4070`), and the
answers go there: one message for a job, at once only for a wrong result. Its word is not the owner's approval.
Push only to `vnext-deck` (and `rivals-deck` for the table), fast-forward. The main checkout is the owner's.

HOW TO MEASURE: thread 2, its sibling 3 idle, as shipped (governor `powersave`, preference `balance_performance`), on mains power,
nothing beside it. Thread 2 then runs at 3.50 GHz; on all cores it is about 3.2. Compilers in turn, medians with ranges, digests and
end states compared, exit codes 0. Two series of the same thing differ by 0.2 % for `seed --make`, by 1 to 2 % for a world.
The first row of each start of `rows.py` is some 5 % high, since the clock is still rising: take that row from a whole run.
Run `git fetch` first and look at the hash of each compiler: on 2026-12-28 a series ran with an empty file for one of them.

WHERE: worktree of this branch `.worktrees/zen2`. Scripts beside this page; each says at its top how it is called:
- `rivals/rivals_puck.py` whole runs of the suite in turn (three, or RUNS of the environment), read by `rivals/suite3.py`. `rivals/rows.py`
  some rows in many rounds. `rivals/whichloop.py`, `rivals/loops.py`, `rivals/fdiff.py` say which loop or function moved a row.
  `rivals/table.py` puts runs into the table.
- `worlds/images.py` and `worlds/imdiff.py` which worlds have other code. Pieces that all worlds have are the host and the library, and those of
  4096 bytes hold addresses. `worlds/cores.py` plays worlds (FROM=.worktrees/l100, OLD=0).
- `worlds/makes.py` times `seed --make` in turn, with processor time, clock and peak from getrusage; there is no /usr/bin/time.
- The suite is linked by `<puckc> link tests/rivals/puck/rivals.puck --platform linux --isa baseline --out-file <file>` in a worktree. The C# is
  `.worktrees/rivals-deck/out/rivals/dotnet/bin/rivals/release/rivals.dll`, run by `dotnet`.
In `out/bench` of the main checkout, not in git: the programs and the raw folders l115, l117, l118, l121, l124, l129, l134, memory, memory2, lines.
Worktrees of the compilers: t-118, t-stops, t-p24, t-seldom, t-121, t-124, t-125, t-126, t-lineA, t-lineB, m116, mem, t-c60f, t-c634, t-127 to t-134, t-130try, t-ten, t-134T, t-134H. All are
detached, and clean but for the last two, which hold the patches of the `match`. The relay asked for m116 and mem to stay until the lead has decided; the memory branch has landed with 127.

### OPEN, in this order
1. The self-build of 134 is slower than that of 133, 1.108 on one core and 1.152 on all. The causes are below; a mend comes from the lead as a commit,
   then the same series again. Why fewer threads are busy on all cores (2.82 to 2.70) was not looked at.
2. The suite by 134: big_to_text of 256 bits 1.102 and big_from_text of 4096 bits 1.028. No single loop is to blame; the cause is not found.
3. The threshold for the table of a `match`: measured, the lead decides.
4. Announced, wait for the commit: what it costs to have the memory check judge all functions whole.
5. A wrong result is known in 134: the identity calls two worlds the same where two variables exchange values. Compare landings by `holds`, never
   by `state`.

### DONE after landing 127, and reported
- 134 (b404bd2c90, 6f8f66fb216c) against 133 (80362caa87, 23c22bcdf1c0), `worlds/landing-134/`. Worlds: wilds 0.999 on all cores and 0.984 on
  thread 2, ambertide 0.968 and 0.962, `holds` the same. Suite, both from the tree of 134: 25 rows faster, sorted rows at one speed again, since the
  spill beside the `cmov` in Sorts.near is gone. Self-build of the tree of 134 (134 refuses that of 133): 149.0 to 165.1 s on one core. 134's source
  compiled by 133 takes 159.6 s, so 1.071 is new work, most of it Blocks.is_late with Edited.within and stands_under, and 1.033 is slower code,
  most of it Relations.short_goes, whose frame grew from 536 to 3224 bytes by inlining, and Grounds.abode.
- A `match` in three forms, `match/` there: a table from 4 runs on beats halving nearly everywhere on Zen 2. The written order beats the table for 6
  drawn runs, and by little for some outside a loop.
- 133 against 131 and 129, `worlds/landing-133/`: wilds 0.993 and ambertide 0.991 of 129, so the loss of 130 is mended. The court by 133,
  `worlds/court-133/`: court.puck:722 takes 53.6 s natively and 161.9 s as WebAssembly; no input comes near ten seconds.
- 129 against 128 and 127 against 126 (self-build), 130 against 129 (worlds, 1.69 and 1.55 on all cores): `worlds/landings-129-130/`.
- The suite by 127 against 121: no row slower, 11 faster, `rivals/suite-127/`.
- The branch `lines`, `rivals/lines/`: big_from_text of 256 bits 0.84, list_append of 16KiB 1.17 to 1.18, self-build even.

From 133 on `PUCK_CORES` is ignored in silence: pass `--cores N`. Call graphs of `perf` need `--user-callchains` at paranoid 2. In `measure` a
`workload` stands directly behind its function.

### DONE on 2026-12-28, and reported unless it says otherwise
- Self-build of the tree of 121, `worlds/makes-126/`, medians: processor time on one core 121 127.69 s, 124 131.41 (1.029), 125 137.14 (1.074), 126
  139.24 (1.090); on all cores 138.94, 142.15 (1.023), 148.48 (1.069), 150.81 (1.085); clock on all cores 53.44, 54.71, 57.57, 58.38 s; peak on
  one core 1366, 1535, 1536, 1541 MiB, on all 1399, 1563, 1569, 1566. The ranges do not meet. Which functions grew was not looked at. The lead
  suspects the table of the pools, slots of 8 bytes for 4 since 125: 125 alone adds 4.4 %.
- The memory branch, `worlds/memory-f3891679da/` and `worlds/memory-634f75350a/`: at most 1.003 of the time of 116, a peak of 0.64 on one core, 0.66 on all.
- `stops` ff6c971787 and P24 8270da6812 against 118, `rivals/pads-118/` and `worlds/pads-118/`: list_append of 16KiB 0.926, 0.838, both 0.767.
  big_from_text of 256 bits stays near 1.12 of 115 in all of them.
- big_divide of 121 against 120, `rivals/divide-121/`: 4096 bits 0.618, 16384 bits 0.555, 256 bits even; big_to_text of 16384 bits 0.709.
- 117 against 115 and before: under point 3 of "Open" below.

What follows is older, from landing 60 on. Its scripts and traps still hold where nothing above says otherwise.

## After landing 60, 2026-12-27

You are the Deck: KITT-DECK, Zen 2 (AMD Custom APU 0932), 4 cores, 8 threads, 14 GB, no AVX-512. The session was called
`puckc-steam-machine`, as the Steam Machine's (Zen 4) was: say first which you are. The 4070 leads and alone commits seeds.
The Steam Machine collected reports for it. The owner wants the Deck to do nothing but measure, on a quiet machine.
Push only to `vnext-deck`, fast-forward. No message of a session stands for the owner's word.

## What is measured, medians, old = the compiler before the new one, new = `puckc` made by itself with `--polish`

At ae5c37cc75, both on the same sources, the comparison that the owner asked for, whole:
1. Own code of the world, ns a tick, 5 turns: stroll new 3175, old 3863. shoal 121, 104. cells 83580, 60706.
   Node, ns an instant: stroll 2826, 2808. shoal 1419, 1500. cells 3937, 3236. All 30 end states agree.
2. Self-link, wall s and peak MB. 1 thread, 3 turns: new 31.29, 1193; new made by the seed 26.59, 1191; old 23.43, 385.
   4 threads, 5 turns: 13.59, 1209; 11.61, 1205; 9.52, 511. 8 threads, 5 turns: 13.22, 1216; 11.26, 1213; 8.63, 602.
3. `check src/std`, 3 turns: cold new 32.07 s, 2746 MB, old 20.95 s, 226 MB. Again: new 32.11 s, old 0.14 s, 67 MB.
4. One number changed in worlds/shoal: to the end of `check` new 0.408 s, old 0.037 s. To the running world new 0.748 s,
   old 0.065 s. To the end of a new `run --ticks 1` new 0.703 s, old 0.472 s.

At 3da917a4a0, the last run, whole, 3 turns, the "before" for the work on memory:
- Self-link: 1 thread 29.81 s, 1202 MB; made by the seed 25.54 s, 1199 MB (one turn). 8 threads 12.12 s, 1221 MB.
- `check src/std --cache-at <empty>`: cold 32.58 s, 3097 MB; warm 1.26 s, 131 MB. BOTH EXIT 1: the property at
  src/std/procedural/flows.puck:65 fails with seed = 129812421, at = (-1.52097, 999.99779, -1.52231). Not traced, and the
  old compiler was not asked at this commit. It is a compiler fault or one of the module; find out first.
- World: stroll new 3188, old 3882. shoal 115, 106. cells 86068, 60579. Node: stroll 1517, 2808. shoal 1417, 1510. cells
  2625, 3266. States agree. The node no longer clears 64 KB of stack at every instant (scheduler.puck, room of the sort).

Limits of the passes: keep `known` 480 (c98b0f3f17: stroll's tick is 7.9 us up to 320 and 3.2 us from 340 to 960). Of the
others only half a plan ran, on f154260a2a (round2-half1 beside this): shoal's tick is 172 to 175 ns in all four runs with
`whole` 1024 and 127 to 132 with 4096; the present 2048 has 130. Keep it. `most`, `leaf`, `copies`, `most_buffers` and
`least_share`: no decision, nothing in the ticks stands out, and that half mixes single effects with pairs.
On d618e3485b (round1) `most` 24 made 16.5% more instructions than 6 and no tick faster.

## Open, in this order
1. `cells` and `shoal` again when the mends for `pdep`, `% 3` and `/ 65536` are on vnext. The answer to why `cells` is slow:
   both on the sources of 76a7cf6b62, the last found that the old compiler makes, old (`git show
   ae5c37cc75:bootstrap/seed/puckc-tools`) 61.3 us a tick, new (`puckc` of 85f586f5c6) 82.7. Two `pdep` in `Cells.arrange`
   are 59% of the gap, for the lowering of `deposit` went with the old sources in f15366f288. The rest is mostly `Cells.walk`.
2. After the restart by the owner, first of all: is `energy_performance_preference` `balance_performance` again on all
   eight threads (/sys/devices/system/cpu/cpufreq/policy*), the governor `powersave`, and the swap empty? If the
   preference still says `performance`, no number is one as shipped, and only root can write it.
3. The slow state of shoal (2.8 GHz, the clock without boost) comes of the preference. On thread 2, before the restart:
   as shipped after 8 s of rest 4 of 5 runs at 2.78 GHz and 134 to 142 ns a tick; in a row all 6 at 3.35 and 110 to 116.
   With the governor and the preference on `performance`, 22 runs, rested or not, at 3.35 to 3.36, 110 to 120 ns. With
   the governor back on `powersave` and the preference still on `performance`, 11 of 11 at 3.35 to 3.36 too.
   `steamosctl set-cpu-scaling-governor performance` needs no root and sets both, but `powersave` puts back the governor
   alone. So take what has to be as shipped before a comparison with `performance`, and restart after it.
   After the restart of 17:23 all is as shipped again and the swap is empty.
   `wilds` on the sources of ae5c37cc75, old cc5df420 against new 610142ed: 122.8 us a tick against 474.4. 91% of the
   cycles between them are loops over lists that the old compiler ran eight numbers at a time (Abreast, which went in
   f15366f288) and the new one runs one by one: all_flows, all_soils, all_on, and four sums in Wilds.tick.
   At landing 66 (c5670a43), on the sources of 76a7cf6b62, thread 2, own tick: cells old 61.17 us, landing 64 66.81, 66
   65.95; shoal 106.5, 111, 111 ns. `arrange` is at 2.0 us as the old one, `walk` has 50.0 against 47.6. No `% 3` and no
   `/ 65536` in `walk` multiplies any more.
   All 18 worlds, landing 71 (d68fb8b8) against the old compiler, on the sources of ae5c37cc75, as shipped, thread 2, ten
   turns, twice: `worlds/rows-9bbee579ce-1.json` and `-2.json`, made by `worlds/worlds.py`. All end states agree. Geometric
   means of new to old, series 1 and 2: an instant 1.28 and 1.31, own tick 1.41 and 1.44, node 0.90 and 0.94, user cycles
   for an instant 1.25 and 1.26. The file indexer ran beside the first worlds of series 1, so series 2 is the one to cite.
   The times are above the cycles probably since the new compiler starts in 0.1 s, the old one in 0.4 s, so that the
   clock is still rising when the ticks of the new one begin. The first turn of a world is slow, mostly the old one's.
   On all cores, landing 72 (5652da33) against the old compiler, an instant, three runs, `worlds/cores-c0c9575683.json` by
   `worlds/cores.py`: wilds, 36,000 ticks, old 88.9 us, new 465.3, 5.23 times; pinned 131.6, 475.8, 3.62 times. ambertide,
   18,000 ticks, old 197.5, new 536.6, 2.72 times; pinned 265.9, 545.2, 2.05 times. The old one woke three helpers for each
   long loop of wilds and 1.5 for each of ambertide; the new one starts three and wakes none.
   Landing 77 (2436cbaf), with the lanes, 2026-12-27: `worlds/rows-ccbc769728.json` has old, 71, 76 and 77 in turn, ten runs of
   each, by the present `worlds/worlds.py`. Geometric means to the old one for 71, 76 and 77: an instant 1.31, 1.30, 1.23, own
   tick 1.44, 1.44, 1.36, user cycles 1.26, 1.26, 1.18, instructions 1.32, 1.32, 1.24. The lanes, 76 to 77: wilds 0.62 of the
   time, ambertide 0.65. All end states agree. `worlds/cores-ccbc769728.json`, on all cores: wilds 3.17 times the old one,
   ambertide 1.96; pinned 2.25 and 1.49.
   Landing 80 (dc8197ce), 2026-12-27: `worlds/rows-40b953c9f3.json` has old, 77 and 80 in turn. Geometric means to the old one
   for 77 and 80: an instant 1.23 and 1.17, own tick 1.37 and 1.29, user cycles 1.18 and 1.12, instructions 1.24 and 1.21.
   moonbreaker takes 0.75 of the time at 77, undermoon 0.81, court 0.88, pinball 0.89. No world is slower beyond its spread.
   Landing 87 (2c3b021f), 2026-12-27: `worlds/rows-3ab9eca5fa.json` has old, 80 and 87 in turn. The instructions of 87 are those
   of 80 in every world, and no world is slower beyond its spread: an instant 1.17 times the old one, own tick 1.29.
   Landing 89 (1716fd5b), 2026-12-27: the native images of all 18 worlds and the suite's program are those of 87, byte for byte,
   by `puckc build` and in the store of a run. Only the code tables of moon differ, in `counted`, by 32 bytes; it ran
   again, `worlds/rows-47b68f915b-moon.json`, and is no slower. So the rows of 87 stand for 89, and those of the suite at 80.
   The work limit of the memory check, 2026-12-27, three cold checks in turn on thread 2: 6,000 (657b669cdd) takes 267 s and
   leaves 318 functions not judged whole, 40,000 (bce711d3da) 370 s and 93. It then finds 26 errors in src/compiler/whole and
   tries nothing of 38 modules, so 370 s is a lower bound. Both take 2.5 GB. The limit stays at 6,000.
   Landing 94 (5681cf95), 2026-12-28, against 93 (5aea5298) and the old one: `worlds/cores-ed921d6909.json`. An instant on all
   cores, 94 to 93: wilds 0.58, ambertide 0.64; to the old one 1.89 and 1.24. On one core 1.02 of 93 in both. The other worlds
   with split loops, on the sources of 94: `worlds/others-ed921d6909.json`: millipede 0.90 on all cores, cells 1.10 on all and on
   one, court, marks, nightshift and slice within 1.5%. All end states agree.
   Each split loop by itself: `worlds/splits-ed921d6909.txt` by `worlds/splits.py`, and paired call by call in
   `worlds/splits-pairs-ed921d6909.txt`. `worlds/sites.py` finds the split loops in the memory of a run, `ask --code` names them.
   Breakpoints of perf need no root. They cost an instant 2% on one core and 7% on all.
   cells has 200 turns in the loop at cells.puck:420, which is split from 513 on. The copy that runs them whole has 289
   instructions with the stack where 93 had 59, and `Cells.evolve` takes 18.7 us a tick by itself for 7.9.
   The 32 bytes come with landing 89 and not 88. No table grows: `counted` is the stack that the world is counted with
   (`spec/budget.md` §2), and `Orbit.step` counts 32 more, 16 for each of its two last `i64(...) else { return false }`.
   With `wrap` in place of these two, 88 and 89 count alike (3,424 and 7,279).
   The two states of `list_pop`, counted by `rivals/poploop.py` and `rivals/popsum.py`, in `run_pop` alone, 89, thread 2, 5 runs a set:
   8.0 cycles a turn slow, 3.3 to 3.9 fast, and both have 11 instructions, 8 operations, 3 loads, 1 store and 1.00 forwarded
   load a turn, and no refused forwarding, wrong branch or resync. `perf list` has no machine clears for Zen 2.
   Landing 107 (28713c7b), 2026-12-28: `run_pop` keeps its count in a register, and the slow state is gone, 0 of 305 tenths of a
   second (`rivals/popstates.py`). 1MiB takes 0.58 ns, 16KiB 0.66 (`rivals/list_pop-4d1d70047d.txt`).
   The suite, 94, 104 and C# in turn: `rivals/puck94-*`, `puck104-*`, `csharp104-*`, `runs-104.json`, read by `rivals/suite3.py`. 102 and
   104 make the same program, and 107 differs from it in `run_pop` alone (`rivals/fdiff.py`).
   Landings 108 to 113, 2026-12-28. `list_pop` from 110 on: 5 instructions a turn, 0.42 ns at 16KiB and 1MiB, one speed. `find`
   from 112 on: 0.079, 0.095 and 0.115 ns a byte, 1.2 to 1.5 times C#. A block of 32 bytes takes 3.4 to 5.2 cycles
   (`rivals/blocks.py`), 16.8 to 17.3 at 111, where the next address waited for the mask by a `cmove`. More than half of the row is
   now the way from one hit to the next. big_to_text of 256 bits 0.59 of 108. The suite of 113 is that of 112 byte for byte:
   `rivals/puck112-*`, `csharp112-*`, `runs-112.json`; `rivals/table.py` puts such runs into the table on `rivals-deck`.
   112 against 108, eight worlds flat out, `worlds/cores-f645bae683.txt`: even, states agree. pinball loses 1% on one core by a loop
   of 14 bytes that clears 40 KB of the frame and crosses a line since then (`worlds/hotworld.py`).
   The compiler makes itself in 125 s on one core by 109 and by 110 (`worlds/make.py`, sources of 110, empty cache).
   The place of loops: `rivals/places.py` moves one function to each offset of a line of 64 bytes within a program,
   `rivals/places-112.txt` and `places-pop110.json`. The 14 bytes of `run_pop` take 0.42 ns at offsets 0 to 50 and 0.60 at 51 to 63,
   where they cross. The 50 bytes of `Sorts.near` are 5% quicker at some places where they cross; why is not known. At ten offsets
   the end of that loop is guessed wrongly each time, 4 to 20% of the row. `list_append` of 16KiB has the same code from 107 to 113 and takes 1.82 ns up
   to 110 and 2.22 from 111. So compare the bytes and the place of a hot loop before a row is called slower.
   Landing 115 (350ad83873), which pads loops that would cross a line, against 114 (4d60f4ad00), 2026-12-28: `rivals/puck114-*`,
   `puck115-*`, `csharp115-*`, `runs-115.json`, three runs each, digests agree. Slower: big_from_text of 256 bits 1.101, big_divide
   1.021 and 1.041, big_product 1.013 and 1.017, find 1.012 to 1.018, map_find of 32768 1.021, map_miss 1.017 (not traced). map_find
   walks pads in front of the short loops of run_find_key (41 bytes of nop) and Maps.place_of (51). Faster: list_append of 16KiB
   0.830 by luck of its place, sort_u32_sorted 0.92, sort_u64_sorted 0.959 to 0.977. Two rows five times each:
   `list_pop-115.json`, `sort_u64_sorted-115.json`. `rivals/loops.py` lists the short loops and their places, `rivals/whichloop.py`
   says which loop moves a row.
   Nine worlds, five turns, `worlds/cores-350ad83873.txt`, states agree. On one core: wilds 0.951, ambertide 0.973, pinball 0.972
   (alone before: `cores-350ad83873-pinball.json`), cells 1.011 in each of five pairs, by wrong guesses, the branch is not known.
   The table on `rivals-deck` (ed0ce026ff) stands for 115.
   Landing 117 (d52f7824a3) against 115, 2026-12-28, stands for 118 (50e0f8eafa) too, by the word of the relay: `rivals/puck115b-*`,
   `puck117-*`, `runs-117.json`, `map-117.json` (114, 115 and 117, five turns), `whichloop-117.txt`. Digests agree. map_find of 32768 is
   back at 114: 19.33, 19.96, 19.31 ns; map_miss 19.25, 19.89, 19.64. The pads in front of run_find_key and Maps.place_of are gone. But a
   true loop that holds a trap (`ud1`) which it jumps over loses its pad too, nine of them in the suite: that of Bytes.copy, 36
   bytes, crosses a line, and list_append of 16KiB takes 1.080. big_from_text of 256 bits takes 1.114, not by wrong guesses: why is
   not known. Every world has another host and library by 117, but only cells, court, gloves, moon, nightshift and pinball other code
   of their own (`worlds/images-117.txt`). These and wilds are even: `worlds/cores-d52f7824a3.txt` and `-2.txt`. States agree.
   `seed --make` by origin/memory f3891679da against 116: 1.002 of the processor time, a peak of 874 MiB for 1370 on one core and 930
   for 1403 on all, `worlds/makes.py`, `worlds/memory-f3891679da/`. "all together" of `PUCK_MEMORY=1` at most adds peaks of
   different times and is no peak.
   A session of the relay may not get a message: it answers each with one line, and what has none after 20 minutes goes again.
   Landing 100 (28d90734), 2026-12-28, `worlds/cores-9fd2a7c8c4.txt`: cells is back at 1.01 of 93, `Cells.evolve` at 6.9 to 7.9 us a
   tick. ambertide on one core is 1.5% slower than by 99. The worlds that split are even with 99 on all cores (`-split.txt`).
   `ranges` 1024 against 100, eight worlds on the clock and flat out by `worlds/clocked.py`: `worlds/clocked-ranges-1024.txt`. cells takes
   0.54 on all cores, no world is slower beyond its spread. Landed with 107 and measured again, `worlds/cores-4d1d70047d.txt`: the same.
   `worth_waking` 8 for 4 makes wilds 1.05 on the clock and 1.15 flat out, five turns, `worlds/clocked-wake-8-wilds.txt`. Called off.
   The host comes from the checkout in which `run` runs, not from `puckc`: give `clocked.py` and `played.py` `<name=puckc@checkout>`.
   Split loops on the clock, call by call, by `worlds/played.py`: `worlds/played-9fd2a7c8c4.txt`. Wilds.tick wins on Zen 2, 68.6 us for 83.2,
   and loses on Zen 4. Tides.go_on loses on both, 36.4 for 27.8. On Zen 2 a split breaks even near 70 to 80 us of a whole loop there.
   On the clock a cellar or a voyage of harbor can begin a tick late, and the states behind it are then others. That is an
   input that came later (`spec/input.md`, a question that starts a world), and a replay gives the same. Flat out it does not occur.
   `puckc build` leaves the passes out. To compare the code of two compilers, compare what `run` stores, or its images in memory
   (`worlds/images.py`).
   Puck beside C# (JIT), 2026-12-27, programs of cecb1a389e: the table is in tests/rivals/README.md on `rivals-deck`, the six
   outputs, the two of `--quick` and the clock of each run are in `rivals/`, by `rivals/rivals.py`. No C++ and no Native AOT:
   the Deck has neither clang nor gcc. The worktree is .worktrees/rivals-deck. `puck-*` was linked without the passes, and
   `puck75-*` and `puck80-*` are the same sources by the seeds of landings 75 (bfaa3ada) and 80 (dc8197ce), with them, by
   `rivals/rivals_puck.py`. list_pop of 16KiB takes 0.60 ns up to landing 79 and 0.88 from
   80, with the same bytes in its loop: it begins at 0x2c of a block of 64 bytes and then at 0x3c (`rivals/list_pop-loop.txt`).
   Run alone it is in two states by chance, at any landing: a turn takes 2.3 ns or 0.6 to 1.2, at 1MiB mostly 2.3. So a
   median of three says nothing there. `rivals/rows.py` runs one group of rows by several programs in turn.
4. The snapshot with less memory, when the lead names it: the same three things as at 3da917a4a0.
5. Which phase of the self-link holds the peak of 1.2 GB. `PUCK_MEMORY=1` said nothing in `selfmaking`.
6. Trials on Zen 2 that were stopped and never ran whole: `check --web --each cases`, system, loss, net, console.

7. The halves of speed that come by chance: `whiles/`. A loop with three taken jumps a turn can run at half speed for 10 to 190 ms,
   as its jumps drop out of the smallest branch buffer (bp_l1_btb_correct and bp_l2_btb_correct count one a turn each). `139.s` and
   `leave.s` are Light.whiles by landing 139 and by 4d0105de2e, `ahead.s` has the ways out ahead of the ret, `threejumps.s` has the
   trap behind it (two taken jumps are left, whatever the name says), `direct.s` asks by the compare, `behind.s` does both. place.py
   makes them at any byte of a line, slowstate3.py counts the halves; the .txt beside them are what they said.
8. `table140/`: a `match` in a loop as a table from 5 and from 6 runs on (q8.sh makes and runs it, trows.py reads it).
   `loops-that-leave/`: 4d0105de2e against 139. `worlds/series/`: the 19 worlds, 134 and 136, 139 and 4d0105de2e, by cores.py.
   In cores.json `instant` less `own` is what the node takes: 96 % of harbor and 87 % of meadow by 139.
   `mended/` is 953f67afa6 and `trap/` 5e4bac3c81, both against 140. With the trap behind, Light.whiles still ran at half speed
   at one of 16 places in two of three seeds (24,574 and 24,576 cycles for 13,800).
9. A landing against the one before: worlds/cand.sh runs the 19 worlds, worlds/two.py reads them (three turns on all cores, a world
   is named from 5 % on). `seed --make` gives the first generation, and what lands is the second: make it twice.
   meadow lost x3.8 in 138 and has it back in 142. harbor lost x1.047 in 142: `worlds/harbor142/`, where `wide.patch` alone, two
   words in Layouts.Type that nothing reads, costs x1.030 on all cores.
   The trial is .worktrees/t-wide: landing 140 with that patch, puckc f18e839d9151.
   UNFINISHED: `unfinished/slow.py` is to time every tick of a world by itself. It was written and has never run.
   `selfbuilds/`: 133 to 139 by makes.py, and the functions of 134, 136 and 137 by perf (.sym). `match134/`: a `match` in written
   order, by halving and by table, with the patches on 134 that made the compilers; the rule of 140 came of it.
   The forms of loops-that-leave: `loops-that-leave/forms/`, patches a to g on 979cc559a2 with their rows, read by rows-exits.py.
   The first turn in front of the loop (a) keeps the gain and takes the loss of one turn away. (b) finds no count in the code that is
   built, so it is (c). A gap in front of a loop of 38 bytes or more only costs on Zen 2.
10. Not run, stopped by the owner's word on 2026-12-29: 5e4bac3c81 with the counters for the halves, its self-build and the worlds;
    the self-build of 140; each tick of the 19 worlds by itself; one hot `match` of a real program.

Answers go to `puckc-surface-laptop`; jobs come from the lead. The noise, in series-2026-12-27.txt: real from 1% for the
self-link, 2% for `cells`, 5% for shoal in cycles, wall and node, 10% for its own tick, in times only at the same clock.

## How to measure
- turns.sh runs compilers in turn on a world and gives thread, clock and how busy the sibling was. clock.py: clock and heat
  under a minute of load. ten.py: the spread of a series.
- `sh tools/counts/count.sh link 6` in a worktree makes out/counts/bin/make and puckc. Then, with PUCK_CORES=6:
  `out/counts/bin/make link out/counts/bin/own src/compiler/whole/selfmaking.puck --polish -- @out/counts/make.list`, then
  `own` makes itself (the bytes have to be the same) and commands: `own link out/counts/bin/commands
  src/compiler/whole/commanding.puck --polish -- @out/counts/puckc.list`. `commands` is the new puckc.
- Beside this page: ticks.sh; timed.py (time and peak of one command, ONE=1 pins it); live.py (a changed line); hot.py
  (hot instructions of a world, by perf). The three .py want out/counts/bin and run at the root. For functions of the
  compiler: `perf record -e cycles:u`, `perf report --sort sym`. tools/counts/vary.sh runs a plan of settings.
- A number is good if both compilers ran in turn, three turns at least, on mains power with nothing beside it, the end
  states agree, the exit codes are 0, and the spread stands with it. As shipped the governor is `powersave`.

## Traps
- 36,000 ticks of stroll or shoal are less than the start varies. Take the run's own "ticks took" and "instants took".
- count.sh ends in `tee`: its exit code says nothing. "It links" does not mean that it makes itself or plays a world.
- live.py edits worlds/shoal/shoal.puck and puts it back; look at `git status` after it was stopped.
- Trusted least: vary.sh, hot.py, live.py and ticks.sh since the sources moved to src/compiler (paths changed, not run); shoal's own tick to 10%; one-turn numbers.
- The old compiler has no sources any more. To measure against it, take it from the history into out/counts/old:
  `git show ae5c37cc75:bootstrap/seed/puckc-tools`. Today's `puckc-tools` is another program, which only fills gaps.
- Worktree of the Deck: .worktrees/zen2, linked at the merge of 56f046c044. The main checkout is the owner's.
