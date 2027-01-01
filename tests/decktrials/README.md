# Trials of the Humble Gaming Deck

[`src/std/emulators/humblegamingdeck`](../../src/std/emulators/humblegamingdeck/README.md) against others: against itself, and against what others
published about the real machine.

## Without any file

    puckc check --program humble-gaming-deck

[WildPromises](wildpromises.puck) makes [cartridges by chance](wildcartridges.puck) and runs each on two machines, one tick by
tick and one the fast way, and they have to be the same to the last bit after every piece. The programs in them use
registers, banks and interrupts far more than games do. Every now and then the processor is put somewhere else, since a
program by chance soon runs in a circle. It also has the digests of what the plain way made of twenty of them, so nothing
changes unseen. Where a change is meant, first pass the files below, and then take the new numbers.

| Seeds from | have |
|---|---|
| 0 | NROM, MMC1 and MMC3 |
| 1, 2 and 3 times 2^32 | UxROM, CNROM and AxROM |
| 4 times 2^32 | an MMC1 with up to 512 KiB of programs and 32 KiB of memory, which change with the lines of the picture |
| 5 times 2^32 | little loops, of which some only wait and others only look so |
| 6 times 2^32 | programs that ask how far the picture is, and change it on the way |

Whether they would find a mistake is worth a try now and then: put a small one into a copy of `deckrunners.puck` or
`decklines.puck`, and run a few hundred of each. Some show only once in a thousand.

The interpreter gives these up for their length. Machine code and WebAssembly run them to the end.

## With files

No cartridge of anybody is in the checkout. The program takes them by path:

    puckc link tests/decktrials src/std/emulators/humblegamingdeck --platform linux --out-file out/decktrials
    out/decktrials coin 0 AccuracyCoin.nes

| Command | What it does | With |
|---|---|---|
| `steps <file>...` | takes each step and compares registers, memory and every cycle on the bus | the files in `nes6502/v1` of [SingleStepTests](https://github.com/SingleStepTests/65x02) (MIT) |
| `log <nestest.nes> <nestest.log>` | compares each line | `nestest` |
| `verdicts <phase> [option] <cartridge>...` | runs until the cartridge says how it went at `$6000` | those of blargg |
| `pal-apu <phase> <ten cartridges>` | checks the ten distinct titles, the result at `$F8` and the final word on screen | `pal_apu_tests` |
| `coin <phase> <AccuracyCoin.nes>` | runs all of its tests and names what fails | [AccuracyCoin](https://github.com/100thCoin/AccuracyCoin) (MIT) |
| `verdicts-plain`, `pal-apu-plain`, `coin-plain` | the same, tick by tick | |
| `boards`, `boards-plain` | compare the startup and state of 15 cartridges, by relative path | run from the collection directory |
| `lockstep <seed> <pictures> [--pal] <cartridge>...` | runs both ways beside each other with buttons by chance, or with only Start for the seed 0 | any |
| `wild <first seed> <count> <pictures> [--pal]` | the same with cartridges by chance | nothing |
| `speed <pictures> <cartridge>...`, `speed-heard` | pictures a second on one core, without and with the samples | any |
| `hear <ticks> <cartridge>` | writes 800 samples of 16 bits for each sixtieth of a second, 48,000 in a second | any |

The phase sets the initial alignment of the processor and picture clocks. Run `verdicts` and `coin` at phases 0 to 3
on NTSC and `pal-apu` at phases 0 to 4 on PAL. Where `lockstep` or `wild` finds a difference, it looks for the shortest
piece that has it, and tells the instructions in front of it. Use `lockstep 0 120 --pal` followed by the cartridge
paths to compare both runners on PAL, even for a file without a region.

The iNES headers of `5-MMC3`, `6-MMC6` and `6-MMC3_alt` are identical. Give the chip after the phase for
each group that needs it. The same flags work with `verdicts-plain`.

    out/decktrials verdicts 0 mmc3_test_2/rom_singles/5-MMC3.nes
    out/decktrials verdicts 0 --mmc6 mmc3_test/6-MMC6.nes
    out/decktrials verdicts 0 --mmc3-alt mmc3_test_2/rom_singles/6-MMC3_alt.nes

MMC6 has no RAM at `$6000`. The trials observe the program's writes there, including its signature and status.
The processor still reads the open bus. A missing status cannot count as success.

From the root of the NES test ROM collection, run the linked executable with `boards` and again with
`boards-plain`. The paths distinguish the two versions of `mmc5test.nes`. Each case checks the board and
reset vector, runs 120 frame intervals at phase zero with Start held for intervals 60 through 63, and rejects
a jammed processor. Its digest covers the image, the processor and picture registers sampled after each interval,
and the final memories and picture. These are regression values from the tick-by-tick machine. The MMC5 cases
use that machine in both commands. No digest counts as a cartridge's own verdict.

The PAL audio tests leave the region byte at zero. The dedicated command selects the PAL console and takes all
ten files in any order. In a shell that expands wildcards, run it from the collection directory with
`out/decktrials pal-apu 0 pal_apu_tests/*.nes`, adjusting the executable path as needed. A repeated title,
an unfinished screen or a result byte other than 1 fails the suite. For the broader collection,
`verdicts 0 --pal` selects the same timing and keeps the usual `$6000` rule.

An empty comparison, a refusal, a missing verdict or an unfinished AccuracyCoin run fails the command. The
AccuracyCoin table must have 144 distinct results. `log` compares the line and dot of the next PPU access as well as
the processor registers and cycle. `lockstep` and `wild` take 1 to 1,000,000 cartridges and 1 to 100,000 pictures each.

`nestest` and the cartridges of blargg are in [a collection of such tests](https://github.com/christopherpow/nes-test-roms)
that does not say under which license.
