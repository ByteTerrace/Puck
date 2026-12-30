# Who holds the memory of the whole check

Steam Machine, Zen 4, all 12 threads allowed, `--cores 4`, `puckc` built from 15367f75a5 (landing 154), a cold cache for each
run, one run each, nothing else running. Every run ended with code 0.

    puckc check --program puckc --cores 4 --cache-at <fresh> --memory [--platform web] [--passes] [--scribble]

MiB, the most committed at a time. Each row has its own peak, so these need not be at the same time, and "all together" is the sum of
the rows. `--memory` prints this one table at the end of the command, and none after each phase.

| Holder | plain | web | passes | web and passes | scribble |
|---|---|---|---|---|---|
| the steps of the program | 1334.8 | 6098.2 | 4156.0 | 7464.7 | 4341.3 |
| the rest of making a program | 172.2 | 2491.3 | 172.2 | 2491.3 | 172.2 |
| what reading and proving work in | 1659.3 | 1659.3 | 1657.8 | 1659.3 | 1658.0 |
| what the checker keeps of modules | 1244.2 | 1245.3 | 1244.7 | 1243.8 | 1246.4 |
| the bodies of modules | 1052.2 | 1052.2 | 1052.2 | 1052.2 | 1052.2 |
| what runs the tests | 361.0 | 777.0 | 493.6 | 912.6 | 477.0 |
| everything else | 543.6 | 508.0 | 534.3 | 557.6 | 543.2 |
| the lines with `=>` and the rules | 498.8 | 514.4 | 594.9 | 542.3 | 541.6 |
| the linker's placing and the image | 358.6 | 372.1 | 390.0 | 390.0 | 358.6 |
| the finished bodies of the passes | 347.0 | 345.5 | 343.0 | 347.0 | 344.3 |
| what the command holds, with the texts | 162.0 | 163.6 | 163.7 | 165.3 | 163.6 |
| sources and their trees | 147.1 | 147.1 | 147.1 | 147.1 | 147.1 |
| the code of functions as it is made | 65.5 | 113.5 | 69.9 | 113.5 | 68.7 |
| the passes over the steps | 44.6 | 42.7 | 44.2 | 44.2 | 43.7 |
| the types | 26.5 | 26.5 | 26.5 | 26.5 | 26.5 |
| all together | 8018.0 | 15557.1 | 11090.6 | 17157.9 | 11185.0 |
| memory of the process group (cgroup), at most | 3856 | 10816 | 6846 | 12300 | 6978 |
| seconds | 75.68 | 117.34 | 95.67 | 137.68 | 188.93 |

The row of the process group counts all processes of the command and the files that the system kept for them.

## What grows against plain

| | web | passes | web and passes | scribble |
|---|---|---|---|---|
| the steps of the program | +4763.4 | +2821.2 | +6129.9 | +3006.5 |
| the rest of making a program | +2319.1 | 0 | +2319.1 | 0 |
| what runs the tests | +416.0 | +132.6 | +551.6 | +116.0 |
| all rows | +7539.1 | +3072.6 | +9139.9 | +3167.0 |
| the process group | +6960 | +2990 | +8444 | +3122 |

The first two holders have 94, 92, 92 and 95 percent of the growth of all rows. The third is "what runs the tests". No other
row grows by more than 97 MiB.

Not measured: which of the lists of steps grow, how often each is copied, and what of it is copy and what is growth behind it.

## With the cores of a landing

`own` and `--scribble` with 8 cores, `own-web` (`--passes --platform web`) with 4, else the same. The process group had at
most 4312, 7445 and 12264 MiB, and they took 64.68, 160.28 and 137.93 s.

The tables as printed are in [memory](memory). The functions that the memory check did not judge whole, on Linux, are in the two files
`unjudged-*`: 327 by landing 154 and 329 by 9f9797a89a, which stands on landing 153. The two more are `Json.next_in_order` and
`JsonTrees.read_all`.
