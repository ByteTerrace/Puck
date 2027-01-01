# Humble Gaming Brick

A machine that plays the cartridges of the Game Boy and the Game Boy Color, with the picture dot by dot. It is a part of
the engine that any world can take, and a [world](../../../../worlds/humblegamingbrick/humblegamingbrick.puck) that plays a
file which you give it. No game is here, and no program of the makers of the real one.

## Playing

    puckc run worlds/humblegamingbrick --data cartridge=game.gbc
    puckc page --serve

The second command gives a page at `http://127.0.0.1:8080/?play=humblegamingbrick` that asks for the file.

| The machine | Keys | A gamepad |
|---|---|---|
| the cross | the arrows, or W, A, S and D | the stick or the cross |
| A | X or K | the lowest or the right one of the four buttons |
| B | Z or J | the left or the upper one |
| Start | Enter | the small one on the right |
| Select | the right Shift, or Backspace | the small one on the left |
| off and on again | R | |
| how it lies in the hand | | the right stick, for the cartridges that feel it |

What the battery of a cartridge keeps is saved with the world, and stays when you play another cartridge, for the last
eight. `--data battery=game.sav` brings a save from another program, once, and starts the game anew with it.
`--export kept=game.sav` takes one out. These files are the bytes of the memory, as everywhere, and behind them what a
clock on the board says. The zeros at the end are left out.

`--data model=dmg-c` takes another machine. There are fourteen, which differ in what their chips do and when:

| | |
|---|---|
| `dmg-0`, `dmg-b`, `dmg-c`, `mgb` | the first one, and the small one behind it |
| `sgb`, `sgb-2` | the cartridges with one in it that a television console took |
| `cgb-0`, `cgb-a`, `cgb-b`, `cgb-c`, `cgb-d`, `cgb-e` | the one with colours, which is `cgb-e` if you say nothing |
| `agb`, `ags` | the one of 2001 and its successor, as they play these cartridges |

A cartridge begins at once, with everything as the start-up program of that machine leaves it. To see such a program, [make
one](../../../../tests/bricktrials/README.md) and give it as `--data firmware=<file>`, with the `model` that it is for.

The machine keeps its own time, 4,194,304 dots a second, and finishes about 59.7275 pictures in one. The world shows the
last whole one 60 times a second, so about once in 3.7 seconds it shows the same one twice. For even scrolling on a 60 Hz
screen, give the instance of `HumbleGamingBrick` the input `even = true`. It then runs one picture a tick, and games run
about 0.46% faster.

## In a world of your own

[`Bricks`](bricks.puck) has all that it takes:

```puck
let files = Bricks.Files(image = cartridge)
Bricks.listen(&brick, 48000)                                // samples a second, or nobody hears it
if let why = Bricks.insert(&brick, files, .cgb_e) { return }
Bricks.press(&brick, .a | .right)                           // what the player holds from now on
Bricks.run_tick(&brick, files, rate)                        // the world's ticks per second
let color = BrickColors.rgb_of(brick.picture[y * Bricks.wide + x])
Bricks.hear(&brick, &samples)                               // as many as there is room for, the left ear first
let save = Bricks.keep(&brick, &kept)                       // what the battery keeps
```

`Files` has the cartridge, and what else the machine is given anew with each call: a program to start with, and for a
camera 128 by 112 points of what it sees now. `tilt` says how the machine lies in the hand, `shakes` whether the motor in
the cartridge runs, and `aim` where a light gun points.

`Bricks.run_picture` goes to the next whole picture, `Bricks.run` takes any number of dots, and `Bricks.step` is one
instruction. `Bricks.run_joined` has two machines go on beside each other, with a cable between them or with each in the
light of the other's lamp.

A `Brick` holds no address. So `copy = brick` is a save of the whole machine at any tick, and as many as you like run beside
each other. It does the same on every system, down to the last bit, and there is no float in it.

What lasts and what does not: the calls of `Bricks`, the names of the models and the bytes of `Bricks.keep` stay as they are
when boards are added. The fields within a machine are those of this build, as with any state.

## What it is made of

| | |
|---|---|
| [`BrickSteps`](bricksteps.puck), [`BrickProcessors`](brickprocessors.puck) | the processor: what each instruction does and when, and what it works out |
| [`BrickPictures`](brickpictures.puck), [`BrickColors`](brickcolors.puck) | the picture unit, dot by dot, and what a colour is, with those that a machine gives to cartridges without any |
| [`BrickSounds`](bricksounds.puck), [`BrickTones`](bricktones.puck) | the four channels, and the samples of them |
| [`BrickBoards`](brickboards.puck), [`BrickCartridges`](brickcartridges.puck) | ten boards: none, MBC1, MBC2, MBC3, MBC5, MBC7, MMM01, HuC1, HuC3 and the camera; and what a file says of itself |
| [`BrickTimers`](bricktimers.puck), [`BrickInterrupts`](brickinterrupts.puck), [`BrickPads`](brickpads.puck), [`BrickSerials`](brickserials.puck), [`BrickLights`](bricklights.puck), [`BrickSpeeds`](brickspeeds.puck) | the timer, the interrupts, the buttons, the cable, the lights and the double speed |
| [`BrickMemories`](brickmemories.puck), [`BrickCopies`](brickcopies.puck), [`BrickGarbles`](brickgarbles.puck) | the memories, the two units that copy into them, and how the first machines spoil the objects |
| [`BrickModels`](brickmodels.puck) | what tells one machine from another, each difference by its name |
| [`BrickMachines`](brickmachines.puck) | all of it together, dot by dot, and who answers at which address |
| [`BrickStarts`](brickstarts.puck), [`BrickFirmwares`](brickfirmwares.puck), [`BrickTapes`](bricktapes.puck) | what a start-up program leaves, and those programs, made here |

There is one way to run it and no faster one beside it. Only where nothing but a counter moves does a unit say so, and
then its dots cost next to nothing.

### The start-up programs

`BrickFirmwares.build(model, mark, &to)` makes the program that a machine starts with. Nothing of the makers' own is in it:
it shows a mark of its own and hands over with every register, and the timer to the tick, as theirs does. Nobody counted its
cycles. `build` runs what it made on the machine, looks how far the timer and the picture are off, and sets two delays by
that. The `mark` says what is on the screen and whom it lets in:

| | |
|---|---|
| `own` | four letters, colours and two notes; every cartridge whose description adds up starts |
| `era` | one letter; only cartridges with the picture of the makers of that time |
| `house` | the same; only those with the picture of this house |

The programs that come out are under the Apache License 2.0 or the MIT license, as you like. The notice that goes with them
is [FIRMWARE-LICENSE](FIRMWARE-LICENSE).

## How right it is

[The trials](../../../../tests/bricktrials/README.md) ran these. The first two rows are about what one instruction does and how
long it takes. The others are cartridges that find out how a machine behaves, each on the machines that it was written for:

| | |
|---|---|
| [the vectors for one step of the processor](https://github.com/SingleStepTests/sm83) | 469,821 of 471,300 |
| `cpu_instrs`, `instr_timing`, `mem_timing` and `mem_timing-2` of blargg | all |
| `dmg_sound` and `cgb_sound` of blargg | 24 of 24 |
| `oam_bug` of blargg, one by one | 7 of 8 |
| the mooneye test suite | 243 of 243 |
| the same as wilbertpol carried it on | 200 of 275 |
| `dmg-acid2` and `cgb-acid2` | both, and the first on two machines |
| gbmicrotest | 404 of 513 |
| same-suite | 71 of 90 |
| gambatte | 3,572 of 5,227 |
| the mealybug tearoom tests | 3 of 51 |
| age-test-roms | 12 of 94 |
| what is left: turtle-tests, scribbltests, bully, cgb-acid-hell, little-things-gb, strikethrough | 13 of 21 |

Of what gambatte finds wrong, 433 are about what the processor sees on the bus while the objects are copied, 332 about a
window or a scroll that changes while a line is drawn, and 132 about the change of the speed. All of mealybug is about
registers that change while a line is drawn. `oam_bug` 7 comes to no verdict. No game was tried.

- The vectors leave out 28,700 that do not fit into the memory of a real machine. Of those that do not pass, 997 have a STOP
  of one byte, and 482 have an EI wait for the next instruction where interrupts are on already.
- The collection has 126 cases more. They want buttons pressed in turn, or nothing beside them says what should come out.

A clock on a board goes on from what its save says, however long ago that was: the machine knows no time of day, and leaves
the bytes for it in the save at 0.

## What more it could take

- **A board:** a kind in `BrickCartridges.Board`, its number in `set_board`, and its reads and writes in `BrickBoards`.
- **A faster way:** the processor could run ahead for as long as nothing can come in between, and the picture draw whole
  tiles, as [`DeckRunners`](../humblegamingdeck/deckrunners.puck) does for the other machine. The digests of the trials would
  hold the two against each other.
- **The frame around the picture:** `sgb` and `sgb-2` are the machine in that cartridge, and the console around it is not here.
- **A printer** at the end of the cable, which is a machine that answers what `BrickSerials` sends.

## Origin

The older Puck had this machine in C#, and this is that one in the words of this language. All 4,510 cartridges of the
collection went 80,000 steps on each of the fourteen models without a difference between the two: not in a register before a
step, nor in the screen, the samples or the memories. So did 840 programs made by chance, with every board, against the plain
way of the C# one, which looks at each tick.
