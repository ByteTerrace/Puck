# Trials of the Humble Gaming Brick

[`src/std/emulators/humblegamingbrick`](../../src/std/emulators/humblegamingbrick/README.md) against what others published
about the real machine, and against another machine that says the same of itself. No cartridge of anybody is in the
checkout. The program takes them by path:

    puckc link tests/bricktrials src/std/emulators/humblegamingbrick --platform linux --out-file out/bricktrials
    out/bricktrials handoffs

| Command | What it does | With |
|---|---|---|
| `steps <file>...` | takes each step and compares registers, memory and how long it was | the files in `v1` of [SingleStepTests](https://github.com/SingleStepTests/sm83) (MIT) |
| `verdicts <folder> <list>` | runs cartridges that say how it went, each as a line of the list has it | [a collection of such tests](https://github.com/c-sp/game-boy-test-roms), version 7.0 |
| `handoffs [<cartridge>...]` | makes the start-up program of every machine, runs it, and compares what it leaves with what the machine has without one; and tries which marks each of them lets in | nothing, or any |
| `firmware <model> <mark> <file>` | writes such a program | nothing |
| `digests <model> <steps> <firmware, or -> <cartridge>...` | prints eight times so many steps as digests: of the registers, clocks and units before each step, the screen, the samples and each memory | any |
| `trace <model> <from> <count> <firmware, or -> <cartridge>` | prints what goes into the first of them, a line for each step | any |

A model is its place in `BrickModels.Model`, from 0 for `dmg-0` to 13 for `ags`, and a mark its place in
`BrickFirmwares.Mark`.

## The list of verdicts

Each line has five words with tabs between them: how the cartridge says it, the model, for how many pictures it may run, what
has to come out, and its file in the folder. What comes out is `-` where the cartridge itself knows. The program prints each
line again behind `passed`, `failed` or `nothing`.

| The word | What is looked at |
|---|---|
| `text` | "Passed" or "Failed" over the cable, or the status that the cartridges of blargg leave at `$A000` |
| `signs` | six bytes over the cable, which are 3, 5, 8, 13, 21 and 34, or six times `$42` |
| `registers` | the same six in B, C, D, E, H and L once the cartridge has come to `LD B, B` |
| `high` | 1 or `$FF` at `$FF82` |
| `screen` | the last picture, against a PNG with eight bits for a channel or an index |
| `darker` | the same with the colours as gambatte mixes them |
| `digits` | digits in the upper left of the last picture, which are in the names of the cartridges of gambatte |
| `quiet`, `loud` | whether the sound stays the same through the last picture |

    signs	2	600	-	mooneye-test-suite/acceptance/timer/tim00.gb
    digits	11	15	90	gambatte/some_test_cgb04c_out90.gbc
    screen	11	180	cgb-acid2/cgb-acid2.png	cgb-acid2/cgb-acid2.gbc

Many pictures of the collection have fewer bits than eight, and `Pngs` of the library refuses those, so write them anew
first.

## Another machine beside it

What `digests` and `trace` print says nothing by itself. It is there to be held against what another machine prints: an
earlier build of this one, or the C# one that it comes from. What is different first in `digests` says which piece of the run
and which part of the machine, and `trace` then finds the step.

Whether they would find a mistake is worth a try now and then: put a small one into a copy of one of the files of the machine,
and run twenty thousand steps of a few dozen cartridges with the models 2, 8 and 11.
