# The third run of 0.0.1 on the Steam Machine

`vnext-0.0.1` at 990615508c, merged as 4488349068. Every command had an empty cache of its own, and one ran at a time.
Generation 2 of `seed --make` is generation 3 byte for byte, for Linux and for Windows.
[The commands](run3/commands.txt), [the timings](run3/timings.txt) and [what each check ended with](run3/checks.txt)
stand beside this page. In the commands `out/third1` is the folder of the run.

Two ended with 1. `doom-web` is a fault: the interpreter stops in what the passes make of the block at
`src/temp/pc/000/nets.puck:289`, also with `--passes` alone. The compilers of the first two runs say the same of it.
`mutate` ends with 1 since 2 of its 8 mutants were not judged.

## Time and memory

Middle of three. Memory is the peak that the system counts for the whole command.

| Command | Threads | Second run (3114251871) | This run |
|---|---|---|---|
| `seed --make` | core 0, `--cores 1` | 106.4 s, 1.2 GB | 107.1 s, 1.2 GB |
| `seed --make` | 6, one per core | 45.4 s, 1.3 GB | 45.7 s, 1.3 GB |
| `seed --make` | 12 | 44.1 s, 1.4 GB | 44.2 s, 1.4 GB |
| `check --program puckc` | core 0, `--cores 1` | 153.6 s, 2.8 GB | 153.8 s, 2.8 GB |
| `check --program puckc` | 6, one per core | 61.6 s, 3.4 GB | 61.5 s, 3.4 GB |
| `check --program puckc` | 12 | 61.5 s, 4.1 GB | 61.0 s, 4.1 GB |

## Overlapping moves

`puckc measure Overlaps spec/overlaps.puck` on core 0 (Zen 4), cycles a call, middle of [three](run3/overlaps.txt). The
compiler of the second run gives the same for both kinds of code but for 0.2 %, so it has one column.

| Workload | Compiler of run 2 | This one, ISA 2 | This one, `--isa baseline` |
|---|---|---|---|
| `up_4096_by_1` | 8061 | 244 | 309 |
| `up_4096_by_100` | 8076 | 242 | 308 |
| `down_4096_by_1` | 4123 | 186 | 149 |
| `down_4096_by_100` | 4122 | 186 | 149 |
| `up_65536_by_1` | 129028 | 4012 | 4988 |
| `up_65536_by_100` | 129515 | 4006 | 5024 |
| `down_65536_by_1` | 65789 | 3221 | 3086 |
| `down_65536_by_100` | 65767 | 3223 | 3037 |
