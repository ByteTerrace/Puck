# The second run of 0.0.1 on the Steam Machine

`vnext-0.0.1` at 3114251871, merged as 8b14ff1301. Every command had an empty cache of its own, and one ran at a time.
The compiler is generation 2 of `seed --make`, which is generation 3 byte for byte, for Linux and for Windows:
sha256 783f33f4ad8e (Linux) and 34cd93babe8f (Windows).
[The commands](run2/commands.txt) and what each ended with ([timings](run2/timings.txt), [checks](run2/checks.txt),
[what came after](run2/after.txt)) stand beside this page. In the commands `out/second1` is the folder of the run.

## Time and memory

Middle of three. Memory is the peak that the system counts for the whole command.

| Command | Threads | First run (62a679f87d) | This run |
|---|---|---|---|
| `seed --make` | core 0, `--cores 1` | 108.2 s, 3.1 GB | 106.4 s, 1.2 GB |
| `seed --make` | 6, one per core | 46.3 s, 3.2 GB | 45.4 s, 1.3 GB |
| `seed --make` | 12 | not measured | 44.1 s, 1.4 GB |
| `check --program puckc` | core 0, `--cores 1` | 153.2 s, 3.5 GB | 153.6 s, 2.8 GB |
| `check --program puckc` | 6, one per core | 61.9 s, 3.6 GB | 61.6 s, 3.4 GB |
| `check --program puckc` | 12 | not measured | 61.5 s, 4.1 GB |

The report of the first run called its second row "all threads". It gave no `--cores`, and then `puckc` takes one thread
per core, which is 6 here. The processor time shows it: 3 min 47 s for the check in both runs, and 6 min 10 s with 12.

Twelve threads in place of six take 0.1 s off the check and 1.3 s off the build. They cost 0.7 GB and 0.1 GB more.

With 12 threads on the sources of this run, the compiler of the first run held 4,423 MiB at most and this one 3,834 MiB
(one run each).
