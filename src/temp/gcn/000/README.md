# One floor of a Pikmin 2 cave, played by the port and by the original

You need `puckc` (this was tried at fe008d9f2 of `vnext-0.0.1`), a copy of the disc as a plain image or a `.ciso`, and a
gamepad to play. Nothing has to be installed. The copy is only read. `original`, which section 2 alone needs, is not in
this repository: it is the original's rebuilt source (projectPiki/pikmin2 at 33278d4) built for Linux without any library,
and on Windows it runs under WSL 2. `source` has what is built around it, and `scripts/out.sh` links it. Keep it in `O`.

Run everything in the folder of this checkout. `T` stands for `src/temp/gcn/000`, and `O` for a folder outside
the repository. A run of `compare` takes up to 8 GB of memory at its end, so run one at a time.

## 1. Which floors can it play?

    puckc run T/compare --headless --ticks 60 --fresh --data "copy=<copy>" --data names=T/names.txt --data original=T/empty.txt --export report=O/floors.txt

`floors.txt` has a line for each floor of each cave, with the numbers of the kinds of creatures that the port doesn't have
(`c` in a dead end, `d` falls down, `i` holds something). A floor that ends in `all here` is one to take. The last lines
count those floors, and say for each single thing that the port lacks how many floors it alone keeps out.

## 2. The same button presses for both

    wsl -d Ubuntu -e sh -c "O/original record <copy> <cave file> <floor> 1 20 0 0 0 0 3000 > O/original.txt"
    puckc run T/compare --headless --ticks 70 --fresh --data "copy=<copy>" --data names=T/names.txt --data original=O/original.txt --export report=O/report.txt

Under WSL a path such as `C:\x` is `/mnt/c/x`. The first lets the original play the floor by itself, with seed 1 and 20 red Pikmin (then blue, yellow, purple and white
ones), for up to 3,000 ticks. It writes what it pressed, and after each tick where everybody is, how fast and doing what,
as the exact bits. The second plays the same presses with the port and compares each line.

`Duels.stage` in the summary is `agrees` or `differs`, and `Duels.ticks` and `Duels.lines` say how far. `report.txt` names
the first tick that differs and the kinds of things in it. If the stage is `plays`, give it more ticks.

Where the original stops with a line that begins with `astray`, that line says where in its own code: a signal, the tick and
a few addresses in `original`, and nothing of the game's data. `original dice` in place of `original record`, with the same words,
writes for each tick which addresses in its code drew random numbers and how often. That helps where the first line that
differs is `tick`.

## 3. Play it

    puckc run T/play --data "copy=<copy>" --data names=T/names.txt --data play=T/empty.txt --text "words=<cave file> <floor> 1 20 0 0 0 0"

The node of `src/os` refuses this world as it is (`BUD04`): its state, the last one and the snapshots take about 295 MiB,
and the pool `worlds` has 256 MiB. With 512 MiB there it starts.

The stick walks, and the other one moves the squad. The lowest button throws and punches, the right one calls, the left one
sends off, and the upper one goes to the other captain. The left trigger turns the camera, and the right shoulder and the
right trigger bring it nearer and higher. Start sets out again. There is no sound, and no effects are drawn.

A floor is left through its hole or its fountain, and the next one begins with who came along. A level above is played under
the name `course_<number>` in place of `<cave file> <floor>`.

## 4. How far the port is

This is a state of the work, not its end. All of it was compared on made-up copies only (`made-up/`), value by value and
tick by tick. This state has not been run on a real disc.

These agree with the original in the plays that were tried:

- caves from landing to the hole or the fountain: both captains, all Pikmin, carrying, gates, water, honey,
  sprays, sprouts, buds, clogs, eggs, buried treasures, fire, gas, electricity, bombs
- most creatures and all bosses, though some rare moments of the bosses never came up in a play
- a level above from morning to evening: the ship, the Onyons, gates, the way into a cave, who is left behind at sunset
- the counters over the floor, the questions at a hole and a fountain, the pause, and eleven sounds

Unfinished:

- creatures: the butterflies, both breadbugs and their house, the Hermit Crawmad, the Bulbmin
- levels above: sprouts that an Onyon throws, pellet plants, berries, weeds, rocks, bridges, the poison gate, the paper bag,
  the small ones in the grass, and the start of the next day
- most sounds, all effects, and the questions and counters aren't drawn in `play` yet
- two of 16 mixed cave plays (seeds 9001 and 9011) part from the original late, after the parts were joined, and a few rare
  ones are known from before: `GUIDE.md` says how to look into one

## What stays where

`more` holds the modules and programs for the screens, the older checks and the pictures. `made-up` makes the copies of the game
that the tests use, from a number and nothing of the real game. `scripts` holds the commands that the work was done with. They
expect the folders of the computer that it was done on, `fake` for `made-up` and `sh` for `scripts`. `GUIDE.md` explains them.

`original.txt` and pictures of the floor come from the game, so they stay beside the copy and go into no repository.
`floors.txt`, `report.txt` and the summary hold counts, names of cave files and kinds of things only. The license of the
decompilation doesn't cover the game's own code, so neither `original` nor the port belongs in a public repository.
