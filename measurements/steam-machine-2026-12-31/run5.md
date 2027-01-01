# The fifth run of 0.0.1 on the Steam Machine

`vnext-0.0.1` at 209d836514, merged as ee9d439f50. Every command that takes a cache had an empty one of its own, and one
ran at a time. Generation 2 of `seed --make` is generation 3 byte for byte, for Linux and for Windows.
[The commands](run5/commands.txt), [the timings](run5/timings.txt) and [what each check ended with](run5/checks.txt)
stand beside this page. In the commands `out/fifth1` is the folder of the run.

Of 173 commands two ended with 1. `mutate` did since 2 of its 8 mutants were not judged, as in the third run.
`page-builds` did with "out of memory building the program", at 3,655 MiB, as in the fourth.
Doom now holds with `--passes`, also with `--platform web`.

`nettrials` ran four times, once of them with `loud`: 565 held each time, and no count was above what its trial expects.
No visit in Chrome was made, since there is none on this machine.

[The plans](run5/plans.txt) has the plan digest and the seven stack figures of 35 worlds, the same from `compose` for
Linux, Windows and the web. The 34 of [the fourth run](run4.md) have not changed, and `deck` is new.

## Time and memory

Middle of three. Memory is the peak that the system counts for the whole command.

| Command | Threads | Third run (990615508c) | This run |
|---|---|---|---|
| `seed --make` | core 0, `--cores 1` | 107.1 s, 1.2 GB | 106.7 s, 1.2 GB |
| `seed --make` | 6, one per core | 45.7 s, 1.3 GB | 45.6 s, 1.3 GB |
| `seed --make` | 12 | 44.2 s, 1.4 GB | 44.5 s, 1.4 GB |
| `check --program puckc` | core 0, `--cores 1` | 153.8 s, 2.8 GB | 153.7 s, 2.8 GB |
| `check --program puckc` | 6, one per core | 61.5 s, 3.4 GB | 61.3 s, 3.4 GB |
| `check --program puckc` | 12 | 61.0 s, 4.1 GB | 61.6 s, 4.1 GB |
