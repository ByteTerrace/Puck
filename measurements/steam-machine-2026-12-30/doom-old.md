# Doom on the compiler before this one, on the Steam Machine

The eight demos of Freedoom 0.13.0 in the Doom of `origin/vnext-doom` (ee037e525d), built and run by the seed of that commit on
2026-12-30, on thread 4 of the Zen 4, with nothing beside it.

- **Right:** in 112 runs of 112 the digests of all tics are those of the original, natively and with `--end web`.
- **Fast, the bar:** a tic with its picture takes 168 to 243 µs natively and 188 to 289 µs with `--end web`, by the medians below.
- **In time:** the longest tick, which plays 16 tics, took 7.9 ms natively and 9.8 ms with `--end web`. A tic of 35 Hz has 28.6 ms.
- **Small:** the image of the module has 349,480 bytes for Zen 4 (351,216 for Zen 2) and 394,084 as WebAssembly (394,123), data included.
- **Built** from nothing by `compose`, three times: 995 to 1002 ms on one core, 538 to 557 ms on all, 855 to 858 ms for the web on one core.

## How it was run

As the Deck did (`measurements/deck-2026-12-30/doom-old.md` on `origin/vnext-deck`), with its `doomruns` and `doomtable`, seven rounds in turns, each run in an empty folder:

    taskset -c 4 doomruns 7 <folder> <folder of the wads> bootstrap/seed/puckc > rows.tsv && doomtable rows.tsv

- `digests` has `-states` and draws nothing. `pictures` is what a player gets, and the bar.
- The build is not in the times: they are what the node logs of its ticks, times 520 and over the tics of the demo.
- `-timedemo` itself shows the tics and two digests in the picture, and no time.
- The node runs the code for ISA 2 here, the Deck that for ISA 1. `--end web` is no browser. The frequency was not fixed (`powersave`, `balance_performance`).

| data | demo | end | kind | runs | µs a tic | least | most | slowest tick, ms | most |
|---|---|---|---|---:|---:|---:|---:|---:|---:|
| freedoom1 | demo1 | native | digests | 7 | 90.2 | 90.0 | 90.5 | 2.1 | 2.3 |
| freedoom1 | demo1 | native | pictures | 7 | 202.7 | 202.3 | 204.3 | 7.2 | 7.3 |
| freedoom1 | demo1 | web | digests | 7 | 90.4 | 88.8 | 91.1 | 2.6 | 2.8 |
| freedoom1 | demo1 | web | pictures | 7 | 231.6 | 230.4 | 232.5 | 8.7 | 8.7 |
| freedoom1 | demo2 | native | digests | 7 | 107.5 | 106.9 | 116.7 | 2.6 | 2.8 |
| freedoom1 | demo2 | native | pictures | 7 | 190.7 | 190.4 | 191.3 | 5.6 | 5.7 |
| freedoom1 | demo2 | web | digests | 7 | 107.0 | 106.1 | 109.4 | 3.0 | 3.0 |
| freedoom1 | demo2 | web | pictures | 7 | 216.9 | 216.1 | 217.4 | 6.7 | 6.7 |
| freedoom1 | demo3 | native | digests | 7 | 148.6 | 148.1 | 150.7 | 3.1 | 3.3 |
| freedoom1 | demo3 | native | pictures | 7 | 194.1 | 193.6 | 194.8 | 6.1 | 6.2 |
| freedoom1 | demo3 | web | digests | 7 | 148.7 | 147.1 | 151.4 | 3.5 | 3.6 |
| freedoom1 | demo3 | web | pictures | 7 | 218.1 | 217.3 | 218.9 | 7.1 | 7.1 |
| freedoom1 | demo4 | native | digests | 7 | 111.6 | 111.1 | 112.4 | 2.5 | 2.7 |
| freedoom1 | demo4 | native | pictures | 7 | 193.0 | 192.4 | 193.5 | 5.7 | 5.8 |
| freedoom1 | demo4 | web | digests | 7 | 113.1 | 111.1 | 114.0 | 2.9 | 3.1 |
| freedoom1 | demo4 | web | pictures | 7 | 219.3 | 218.4 | 219.7 | 6.9 | 7.0 |
| freedoom2 | demo1 | native | digests | 7 | 71.9 | 70.8 | 72.1 | 1.8 | 1.9 |
| freedoom2 | demo1 | native | pictures | 7 | 242.7 | 241.9 | 242.8 | 7.9 | 7.9 |
| freedoom2 | demo1 | web | digests | 7 | 70.6 | 69.6 | 72.5 | 2.3 | 2.3 |
| freedoom2 | demo1 | web | pictures | 7 | 288.6 | 287.0 | 289.4 | 9.8 | 9.8 |
| freedoom2 | demo2 | native | digests | 7 | 113.3 | 112.9 | 113.5 | 2.5 | 2.7 |
| freedoom2 | demo2 | native | pictures | 7 | 182.6 | 182.2 | 183.2 | 5.6 | 5.7 |
| freedoom2 | demo2 | web | digests | 7 | 113.0 | 112.1 | 114.7 | 2.9 | 3.0 |
| freedoom2 | demo2 | web | pictures | 7 | 203.5 | 203.0 | 203.9 | 6.4 | 6.5 |
| freedoom2 | demo3 | native | digests | 7 | 80.8 | 80.3 | 81.5 | 1.8 | 2.0 |
| freedoom2 | demo3 | native | pictures | 7 | 176.1 | 176.0 | 177.1 | 4.8 | 4.9 |
| freedoom2 | demo3 | web | digests | 7 | 81.1 | 79.4 | 82.6 | 2.3 | 2.4 |
| freedoom2 | demo3 | web | pictures | 7 | 196.9 | 196.1 | 197.7 | 5.7 | 5.7 |
| freedoom2 | demo4 | native | digests | 7 | 124.6 | 123.7 | 126.6 | 2.8 | 2.9 |
| freedoom2 | demo4 | native | pictures | 7 | 167.7 | 167.3 | 168.1 | 6.2 | 6.2 |
| freedoom2 | demo4 | web | digests | 7 | 123.8 | 123.3 | 125.3 | 3.2 | 3.3 |
| freedoom2 | demo4 | web | pictures | 7 | 187.6 | 186.7 | 187.7 | 7.4 | 7.5 |

## Where the time of a tic goes

`pictures`, native. The share is of the samples in the code of the module, the mean of the eight demos:

| Function | Share | |
|---|---:|---|
| `Programs.draw_border` | 21.9 % | copies the frame around the view one point at a time, and asks for each of 53,760 points whether it lies in the view |
| `Scenes.texture_column` | 14.8 % | |
| `Scenes.draw_column` | 11.8 % | walls and things |
| `Scenes.draw_row` | 8.3 % | floors and ceilings |
| `Scenes.draw_wall` | 5.8 % | |

`draw_border` is a matter of the program and not of the compiler: whoever copies the parts beside the view as whole rows saves most of a fifth. If the
new Doom does so, its times say nothing about the compiler in that part.

The old `puckc` has no command that says this. `perf record -e cycles:u` took the samples, the code was read out of the running process, and
[name.py](doom-old/name.py.txt) held it against the listings of `puckc ask --code --called --upper`. Three of the five are the listing, instruction for
instruction. `draw_border` and `draw_row` differ from theirs in the program, so I named them by the loop and by the source. All pieces above
one percent are in [hot.txt](doom-old/hot.txt), the unnamed ones too.
