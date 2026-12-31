# Doom on the compiler before this one, on a Steam Deck

The eight demos of Freedoom 0.13.0 in the Doom of `origin/vnext-doom` (ee037e525d), built and run by the seed of that
commit on 2026-12-30: what a Doom on this compiler is held against.

- **Right:** in 112 runs of 112 the digests of all tics are those of the original (`src/doom/reference/states.sha256`),
  natively and with `--end web`.
- **Fast:** a tic with its picture takes 291 to 415 µs natively and 343 to 514 µs with `--end web`, by the medians below.
- **In time:** no tic came near the 28.6 ms that one of 35 Hz has. The longest tick, which plays 16 tics, took 13.4 ms
  natively and 20.4 ms with `--end web`, so each single tic took less than that.
- **Small:** the image of the module has 351,216 bytes for Zen 2 and 394,123 as WebAssembly, its data included.
- **Built** from nothing in 1.82 to 1.92 s on one core (`compose`, three times), in 0.97 s on all, and in 1.60 s for the
  web on one core.

## How it was run

    taskset -c 2 bootstrap/seed/puckc run src/doom --fresh --out <dir> --data wad=<wad> \
      --text "words=-gameversion 1.10 -timedemo demoN -states" --ticks 520 --keep states=<file> --cores 1

Thread 2 of the Deck, with nothing beside it, seven rounds in turns, each run in an empty folder. The node runs the code
for ISA 1. The frequency was not fixed: the governor is `powersave` with `balance_performance`.

- `digests` is that line. With `-states` a demo draws **nothing**, so these times are of the rules and of the digests.
- `pictures` is the line without `-states` and `--keep`: each tic draws its picture, which is what a player gets, and is
  folded into a digest. For demo1 of `freedoom2` that digest is the same on both ends. The others were not compared.
- The build is not in the times: they are what the node logs of its ticks (`520 ticks took # ns each, and the slowest #`),
  times 520 and over the tics of the demo. The ticks behind the end of a demo are in it. One took about 7 µs, which makes
  1 % of the shortest demo at most.
- `--end web` runs the module through WebAssembly and back to code of this processor. It is no browser.
- A timed demo mixes no sound, and nothing here shows a picture on a screen.

[doomruns](doom-old/doomruns.puck.txt) made the [rows](doom-old/rows.tsv), and
[doomtable](doom-old/doomtable.puck.txt) this table of them. `least` and `most` are over the runs, and the slowest tick
is that of 16 tics: its median over the runs, and the most.

| data | demo | end | kind | runs | µs a tic | least | most | slowest tick, ms | most |
|---|---|---|---|---:|---:|---:|---:|---:|---:|
| freedoom1 | demo1 | native | digests | 7 | 138.4 | 138.2 | 138.7 | 3.6 | 3.7 |
| freedoom1 | demo1 | native | pictures | 7 | 349.6 | 349.0 | 350.6 | 12.2 | 12.3 |
| freedoom1 | demo1 | web | digests | 7 | 139.1 | 138.8 | 139.8 | 4.3 | 4.4 |
| freedoom1 | demo1 | web | pictures | 7 | 423.2 | 422.7 | 425.5 | 15.6 | 20.4 |
| freedoom1 | demo2 | native | digests | 7 | 163.6 | 163.2 | 164.3 | 4.1 | 4.1 |
| freedoom1 | demo2 | native | pictures | 7 | 332.8 | 332.5 | 332.9 | 9.8 | 9.9 |
| freedoom1 | demo2 | web | digests | 7 | 163.7 | 163.3 | 164.2 | 4.8 | 4.8 |
| freedoom1 | demo2 | web | pictures | 7 | 400.3 | 400.1 | 401.7 | 12.4 | 12.5 |
| freedoom1 | demo3 | native | digests | 7 | 226.9 | 226.6 | 227.2 | 4.9 | 4.9 |
| freedoom1 | demo3 | native | pictures | 7 | 345.5 | 344.2 | 349.1 | 10.7 | 10.9 |
| freedoom1 | demo3 | web | digests | 7 | 228.3 | 227.8 | 228.8 | 5.7 | 5.7 |
| freedoom1 | demo3 | web | pictures | 7 | 399.0 | 398.6 | 399.7 | 12.5 | 12.6 |
| freedoom1 | demo4 | native | digests | 7 | 171.7 | 171.2 | 172.2 | 4.0 | 4.1 |
| freedoom1 | demo4 | native | pictures | 7 | 331.4 | 330.6 | 334.1 | 9.7 | 9.8 |
| freedoom1 | demo4 | web | digests | 7 | 173.0 | 172.6 | 173.2 | 4.7 | 4.8 |
| freedoom1 | demo4 | web | pictures | 7 | 403.4 | 403.0 | 404.1 | 12.9 | 13.1 |
| freedoom2 | demo1 | native | digests | 7 | 108.0 | 107.7 | 108.2 | 3.1 | 3.1 |
| freedoom2 | demo1 | native | pictures | 7 | 415.1 | 414.6 | 419.7 | 13.2 | 13.4 |
| freedoom2 | demo1 | web | digests | 7 | 108.5 | 108.2 | 109.1 | 3.8 | 3.9 |
| freedoom2 | demo1 | web | pictures | 7 | 514.3 | 513.9 | 517.9 | 17.4 | 17.4 |
| freedoom2 | demo2 | native | digests | 7 | 175.0 | 174.6 | 175.2 | 4.0 | 4.0 |
| freedoom2 | demo2 | native | pictures | 7 | 321.7 | 321.3 | 322.3 | 9.9 | 10.0 |
| freedoom2 | demo2 | web | digests | 7 | 176.4 | 176.1 | 176.8 | 4.7 | 4.7 |
| freedoom2 | demo2 | web | pictures | 7 | 371.8 | 371.3 | 372.9 | 11.4 | 11.5 |
| freedoom2 | demo3 | native | digests | 7 | 124.8 | 124.2 | 125.7 | 3.2 | 3.2 |
| freedoom2 | demo3 | native | pictures | 7 | 310.3 | 309.5 | 310.7 | 8.1 | 8.3 |
| freedoom2 | demo3 | web | digests | 7 | 126.6 | 125.6 | 127.4 | 3.8 | 3.9 |
| freedoom2 | demo3 | web | pictures | 7 | 363.0 | 362.3 | 364.6 | 10.1 | 10.3 |
| freedoom2 | demo4 | native | digests | 7 | 189.6 | 189.4 | 190.0 | 4.3 | 4.3 |
| freedoom2 | demo4 | native | pictures | 7 | 291.1 | 290.0 | 291.6 | 10.4 | 11.0 |
| freedoom2 | demo4 | web | digests | 7 | 191.5 | 191.3 | 191.9 | 5.1 | 5.1 |
| freedoom2 | demo4 | web | pictures | 7 | 343.0 | 342.0 | 344.3 | 13.3 | 13.4 |
