# The desktop with an RTX 2060, round of 0.0.1

2027-01-02. An Intel i5-8400: 6 cores, 6 threads, 2.8 GHz, no ISA 2. 16 GB at 2,133 MT/s, GeForce RTX 2060 with 6 GB,
driver 621.47, Windows 11 Pro 10.0.26300. No threshold is set by this machine.

NOW is 3f75d0924e. Everything here ran with its compiler.

## 1. Can what the compiler keeps be trusted?

**Not yet: one kind of edit gives a wrong program, and it is the one that was known. 28 other kinds of small edits, each tried
with one cache against an empty one, give the same exit code and the same bytes.**

| What was played | Edits | Result |
|---|---|---|
| [row.txt](trust/row.txt): small programs, each with `check`, `link` and a run of the program, then taken back | 30 | 2 wrong (01, 25), 1 with a line less (23), 27 the same |
| [options.sh](trust/options.sh): one program, each command with other options than the one before | 20 commands | the same |
| [world.sh](trust/world.sh): a copy of `slice`, composed and played for 300 ticks | 4 | the same, with the state |
| [large.sh](trust/large.sh): the library and the compiler, each time with a link of the compiler | 3, and taken back | the same |
| [stopped.sh](trust/stopped.sh): a compose of `doom` that is killed | 6 times | the same, but see below |

Each row of `row-said.txt` also says whether the edit shows in what an empty cache gives. It does in all but 24, where only
comments change and nothing may show.

### Wrong: a constant that a function of another module works out

01 is the control: it was found elsewhere before this round and is mended in the review. The player catches it, so the player
can find something. With the kept cache `link` ends with 0 and makes a program that reads memory after its release. With an
empty one it refuses it with E019. `check` tells it with either.

25 shows how far it reaches: the body that changes can be one further down, in a function that the picked one calls. Its
smallest program is 25 in `row.txt`, and what was said is in [25-kept.txt](trust/25-kept.txt) and [25-new.txt](trust/25-new.txt).

The cause, from reading: the key of a summary (`KeptSummaries.key`) has the tokens of the module and the stamps of its
imports. A stamp leaves bodies out but for those that *its own* constants ran (`Recalling.put_ran`). What the constants of the
module itself ran is in neither. Where it ends:

- 02: the constant stands in the imported module. The stamp of that one has the body, and it is the same.
- 26: a binding picks another function, and no body changes. The same.
- A function that only works out a formula (`return 0`) is in the stamp with its body. The fault needs one that is none.

So a mend has to put into the key all that the constants of the module ran, with what those call. Run 25 on the mend, not 01 alone.

### A line less: a module is known as right though what it names is wrong

23: `Filler` begins to say where a view in a struct of `Shelf` lies. That makes `Reader` wrong, which does not name `Filler`. `Top`
names both. An empty cache says also "nothing is tried of what names a module with a mistake, which leaves out 1 module", and
the kept one does not, three times out of three. Both refuse with the same E019 and end with 1, so nothing wrong passes.

`--cache-report` shows why: `check` first asks `Filler` and `Top`, finds `Top` right and keeps that, and only then does the verdict of
`Reader` fall. `Top` is not asked again. I found no program where this hides more than that line.

### Beside the question: `link` is silent about a line with `=>` that is false

```puck
module Alone
fn half(n: u16) -> u16 { return n & 0x7FFF }
identity(n: u16) { half(n = n) => n }
entry(start: ptr) -> u32 { return if half(n = unsafe { if start == null then 1 else 0x8001 }) > 0x7FFF then 1 else 2 }
```

`check` refuses it (X004). `link` ends with 0 and says nothing of the line, with an empty cache too. The program is right, so the line
was not used. `spec/lang.md` says under "What the arrow changes" that `link` decides this as well. Either that sentence or `link`
is wrong. I did not look for the cause.

### What the edits covered, and what they did not

Covered: bodies one and two calls down, heads, defaults, constants, tables of numbers and of functions, ranges, order and
numbers of types, lengths by formulas, names, a function that moves, a binding, a file beside a source, lines with `=>`,
secrets, effects, depth, foreign names, comments.

Not covered:
- **A command that is killed while it writes.** Each kill came before the first result was written (2 KiB in the folder) or
  after the end. So this shows only that a command killed early leaves nothing harmful.
- Two commands at once with one cache, and a full disk.
- `run` that is saved into while it runs, `page`, UEFI, and programs for the web but for `check --platform web`.
- `puckc rename`, `move`, `change` and `edit`: the edits were written as texts.
- Code for ISA 2 was made and compared, and never ran: this processor has none.

## 2. Does NOW make itself?

**Yes, byte for byte.** The seed made gen1 and gen1 made gen2, for both systems:

| | sha256 |
|---|---|
| `puckc.exe`: seed, gen1, gen2 | `54e590c4e4bfbc12902c6736f19774e6af52e70d53680574ec37b04364f0b8ff` |
| `puckc`: seed, gen1, gen2 | `ec180e405a1db38f237d7df9d3717cf1f242522d8e14bca4b5d2608a5390ac4e` |

MIDDLE (1ed93e58b0) does so too. That was made before the questions were cut.

## 3. What does `wolf` ask of this card?

**0.78 ms for a frame at 1280x720, and `light` takes 0.46 ms of it, 59 percent.** Three runs of 2,000 frames, each from the first tick.
In microseconds, the middle of each run:

| Pass | run 1 | run 2 | run 3 |
|---|---|---|---|
| `light` | 456.1 | 456.1 | 456.0 |
| `heaven` | 152.0 | 151.7 | 153.1 |
| `ground` | 47.04 | 46.81 | 46.81 |
| `grass` | 46.04 | 46.08 | 46.17 |
| `halos` | 30.43 | 30.52 | 30.40 |
| `flock` | 15.90 | 16.00 | 15.84 |
| `veil` | 8.38 | 8.35 | 8.32 |
| `eye` | 6.72 | 6.78 | 6.78 |
| `frame` | 5.60 | 5.60 | 5.60 |
| all | 775.9 | 776.8 | 776.9 |

The longest single frame of a run took 1.2 to 1.3 ms on the card. The first 300 frames of a run are slower, and `profile` leaves them out of its table. The
card idles at 300 MHz, which may be why. Not known: the clock while it drew, other moments of the world, and a larger picture.
Two runs before these went on from a save, so they drew later moments. They are left out.

    puckc profile worlds/wolf --frames 2000 --fresh

## The machine meanwhile

Balanced power plan, left as it was. Discord, OneDrive and a terminal were open and idle. The card was at 40 to 42 °C before each run
of `wolf`, with nothing else at work. The edits of question 1 ran in up to four parts at once, since nothing there is timed: the
seconds in `large-said.txt` and `stopped-said.txt` are no measurements.

## To play it again

From the root of a worktree of its own. `large.sh` changes `src` there and puts it back.

    bash trust/play.sh <folder with row.txt> <puckc> <folder for its files>
    bash trust/play.sh <folder with row.txt> <puckc> <folder for its files> '^25'

These are scripts beside `puckc`, since no command of it holds a kept cache against an empty one over several edits:
`--cache-verify` asks what was kept of the sources as they are. The row was played in two halves, each with one cache for all its edits.

## Not run

`--cache-verify`, the cases, `puckc states`, timings of builds, `puckc land`.
